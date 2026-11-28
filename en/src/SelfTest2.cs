using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;

namespace Promus
{
    // Logic self-tests: settings read/write, rules engine, auto policy decisions, smart plans, advisor texts, leak detection
    internal static partial class SelfTest
    {
        static MemSnap Snap(double totalGB, double availGB, double commitPct, int level)
        {
            MemSnap s = new MemSnap();
            s.Total = (ulong)(totalGB * 1073741824.0); s.Avail = (ulong)(availGB * 1073741824.0);
            s.CommitLimit = 100UL * 1073741824UL; s.CommitTotal = (ulong)(commitPct / 100.0 * s.CommitLimit);
            s.Standby = 2UL * 1073741824UL; s.Free = 256UL * 1048576UL; s.CountersOk = true;
            s.Level = level;
            return s;
        }

        static Process StartProbe(out string probePath)
        {
            // Copy ping.exe under a unique name so that rules can only match this test process and never touch any of the user's real processes
            probePath = Path.Combine(Path.GetTempPath(), "promus_test_probe.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), probePath, true);
            ProcessStartInfo psi = new ProcessStartInfo(probePath, "-n 90 127.0.0.1");
            psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
            Process p = Process.Start(psi);
            Thread.Sleep(500);
            return p;
        }

        static void Logic(List<ProcRow> rows)
        {
            P(""); P("== Logic layer ==");
            string savedDir = Config.Dir; Config nowCfg = Config.Cur;
            string tmpDir = Path.Combine(Path.GetTempPath(), "promus_selftest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            Config.Dir = tmpDir;
            try
            {
                // ---- Settings round trip ----
                Config c = new Config();
                c.AutoEnabled = true; c.AutoAvailPct = 12; c.AutoHoldSec = 7; c.TrimBudgetMB = 4096; c.GameGuard = false;
                c.ProtectText = "keep.exe,Other"; c.GamesText = "game.exe";
                ProcRule r = new ProcRule(); r.Name = "chrome.exe"; r.MemPrio = 3; r.PriClass = 2; r.WsMaxMB = 1500; r.WsHard = true; r.Eco = 1; r.TrimOverMB = 800;
                c.Rules.Add(r);
                Config.Cur = c; c.Save();
                Config.Load();
                Config l = Config.Cur;
                Check(l.AutoEnabled && l.AutoAvailPct == 12 && l.AutoHoldSec == 7 && l.TrimBudgetMB == 4096 && !l.GameGuard, "Settings round trip: auto policy parameters");
                ProcRule lr = l.FindRule("CHROME.EXE");
                Check(lr != null && lr.MemPrio == 3 && lr.PriClass == 2 && lr.WsMaxMB == 1500 && lr.WsHard && lr.Eco == 1 && lr.TrimOverMB == 800, "Settings round trip: all rule fields (including case-insensitive lookup)");
                Check(l.ProtectSet.Contains("keep.exe") && l.ProtectSet.Contains("other.exe") && l.GameSet.Contains("GAME.EXE"), "Settings round trip: lists (.exe added automatically, case-insensitive)");
                File.WriteAllText(Config.FilePath, "samplems=50\nautoavailpct=999\nrule=bad\nrule=x.exe|9|9|-5|0|0|0\n", new System.Text.UTF8Encoding(true));
                Config.Load();
                Check(Config.Cur.SampleMs == 500 && Config.Cur.AutoAvailPct == 60, "Settings: out-of-range values are clamped to the valid range");

                // ---- Leak slope algorithm ----
                List<double> t = new List<double>(), v = new List<double>();
                for (int i = 0; i < 30; i++) { t.Add(i * 10); v.Add(100 + 5.0 * (i * 10 / 60.0)); }
                double r2; double sl = ProcessTable.Slope(t, v, 0, out r2);
                Check(Math.Abs(sl - 5.0) < 0.01 && r2 > 0.999, "Slope: steady growth of 5MB/min → slope " + sl.ToString("0.000") + " R²=" + r2.ToString("0.000"));
                v.Clear(); Random rnd = new Random(7);
                for (int i = 0; i < 30; i++) v.Add(500 + rnd.NextDouble() * 30);
                sl = ProcessTable.Slope(t, v, 0, out r2);
                Check(r2 < 0.5, "Slope: trendless jitter has a very low R² (" + r2.ToString("0.00") + "), so it is not misjudged");
                v.Clear();
                for (int i = 0; i < 30; i++) v.Add(i < 15 ? 200 : 2200);   // One-off step (e.g. a game loading a level)
                sl = ProcessTable.Slope(t, v, 0, out r2);
                Check(r2 < 0.8 || sl < 3, "Slope: a one-off step increase does not count as \"sustained linear growth\" (R²=" + r2.ToString("0.00") + ")");

                // ---- Smart plan ----
                string note;
                List<CleanOp> p0 = Cleaner.SmartPlan(Snap(64, 40, 20, 0), out note);
                Check(p0.Count == 1 && p0[0] == CleanOp.StandbyLow, "Smart plan: plenty of memory → only clear the low-priority cache, no trim (" + note + ")");
                List<CleanOp> p2 = Cleaner.SmartPlan(Snap(64, 5, 20, 2), out note);
                Check(p2.Contains(CleanOp.TrimBackground) && p2.Contains(CleanOp.ModifiedList) && !p2.Contains(CleanOp.StandbyAll), "Smart plan: Tight → Standard plan (" + note + ")");
                List<CleanOp> p3 = Cleaner.SmartPlan(Snap(64, 1, 20, 3), out note);
                Check(p3.Contains(CleanOp.StandbyAll) && !p3.Contains(CleanOp.EmptyAll), "Smart plan: Critical → Deep plan, but never automatically includes \"Empty all process working sets\"");

                // ---- Skip the system-wide flush while gaming ----
                CleanReport gr = Cleaner.Run(new CleanOp[] { CleanOp.EmptyAll }, "Self-test", true, false);
                Check(gr != null && gr.Ops.Count == 1 && gr.Ops[0].Skipped && gr.Ops[0].Msg.IndexOf("game", StringComparison.OrdinalIgnoreCase) >= 0, "In a game: \"Empty all process working sets\" is blocked (" + (gr == null ? "" : gr.Ops[0].Msg) + ")");

                // ---- Advisor texts ----
                List<Advice> a0 = Advisor.Build(Snap(64, 40, 20, 0), rows);
                Check(a0.Count > 0 && a0.Exists(delegate(Advice x) { return x.Text.Contains("No need to clean"); }), "Advisor: with plenty of memory it clearly says \"No need to clean\"");
                List<Advice> a3 = Advisor.Build(Snap(64, 1, 20, 3), rows);
                Check(a3[0].Level == 2 && a3[0].Text.Contains("Critical"), "Advisor: when critical it comes first, at the severe level");
                List<Advice> ac = Advisor.Build(Snap(64, 40, 92, 0), rows);
                Check(ac.Exists(delegate(Advice x) { return x.Level == 2 && x.Text.Contains("Commit charge") && x.Text.Contains("cannot lower"); }), "Advisor: with commit charge too high it explains that cleaning won't help");

                // ---- Rules engine (on the uniquely named test process) ----
                string probe; Process child = StartProbe(out probe);
                try
                {
                    Config.Cur = new Config(); Config.Cur.RulesEnabled = true;
                    ProcRule pr = new ProcRule(); pr.Name = "promus_test_probe.exe"; pr.MemPrio = 2; pr.PriClass = 1; pr.Eco = 1;
                    Config.Cur.Rules.Add(pr); Config.Cur.RebuildSets();
                    List<ProcRow> now = Sampler.I.RefreshProcsNow();
                    ProcRow found = now.Find(delegate(ProcRow x) { return x.Pid == child.Id; });
                    Check(found != null && found.Name == "promus_test_probe.exe", "Rules engine: found the test process " + (found == null ? "?" : found.Name));
                    Rules.Apply(now, 1000);
                    Check(ProcCtl.GetMemPrio(child.Id) == 2 && ProcCtl.GetPriIndex(child.Id) == 0 && ProcCtl.GetEco(child.Id) == 1, "Rules engine: new process gets memory priority=2 / CPU=Idle / Efficiency mode=On");
                    string e; ProcCtl.SetMemPrio(child.Id, 5, out e);
                    Rules.Apply(now, 1001);
                    Check(ProcCtl.GetMemPrio(child.Id) == 5, "Rules engine: applied only once per process (not overwritten again after the user changes it back by hand)");
                    Config.Cur.RulesEnabled = false; ProcCtl.SetPriIndex(child.Id, 2, out e);
                    Rules.Apply(now, 1002);
                    Check(ProcCtl.GetPriIndex(child.Id) == 2, "Rules engine: does nothing once switched off");
                }
                finally { try { child.Kill(); } catch { } child.Dispose(); try { File.Delete(probe); } catch { } }

                // ---- Auto policy decisions ----
                Config cfg = new Config();
                cfg.AutoEnabled = true; cfg.AutoAvailPct = 10; cfg.AutoHoldSec = 3; cfg.AutoCooldownSec = 60; cfg.GameGuard = true;
                cfg.AutoProfile = 0; cfg.TrimMinMB = 60000; cfg.AutoCommitPct = 85;   // Trim threshold set so high it can never match, so the cleanup itself does nothing
                Config.Cur = cfg; cfg.RebuildSets();
                FgInfo desk = new FgInfo(); FgInfo game = new FgInfo(); game.Fullscreen = true; game.Name = "game.exe";
                List<ProcRow> none = new List<ProcRow>();
                MemSnap low = Snap(64, 4, 30, 2);   // available 6.25%
                Auto.Tick(low, desk, none, 0);
                Check(Auto.Status.Contains("0/3"), "Auto policy: condition just met, timer starts (\"" + Auto.Status + "\")");
                Auto.Tick(low, desk, none, 2);
                Check(Auto.Status.Contains("2/3") && !Cleaner.Busy, "Auto policy: hold time not reached yet, does nothing (\"" + Auto.Status + "\")");
                Auto.Tick(low, game, none, 3.5);
                Check(Auto.Status.Contains("Game guard"), "Auto policy: full-screen game + Tight → holds off (\"" + Auto.Status + "\")");
                CleanReport before = Cleaner.Last;
                Auto.Tick(low, desk, none, 4);
                Check(Auto.Status.Contains("Auto-cleaning"), "Auto policy: back on the desktop and still met → triggers (\"" + Auto.Status + "\")");
                for (int i = 0; i < 100 && (Cleaner.Busy || Cleaner.Last == before); i++) Thread.Sleep(100);
                Check(Cleaner.Last != null && Cleaner.Last != before && Cleaner.Last.Source.StartsWith("Auto/Gentle"), "Auto policy: a cleanup really ran, source=" + (Cleaner.Last == null ? "none" : Cleaner.Last.Source));
                Auto.Tick(low, desk, none, 10);
                Check(Auto.Status.Contains("Cooling down"), "Auto policy: no repeated trigger during the cooldown (\"" + Auto.Status + "\")");
                Auto.Tick(Snap(64, 40, 30, 0), desk, none, 80);
                Check(Auto.Status.Contains("Watching"), "Auto policy: back to watching once memory recovers");

                // Critical + game: only the gentlest plan
                string critSrc = null;
                CleanReport b3 = Cleaner.Last;
                Auto.Tick(Snap(64, 1, 30, 3), game, none, 200);
                Auto.Tick(Snap(64, 1, 30, 3), game, none, 204);
                // First wait until "a new report appears", then until not busy; checking only Busy would wrongly conclude it has finished before the cleanup thread has even started
                for (int i = 0; i < 150 && (Cleaner.Last == b3 || Cleaner.Busy); i++) Thread.Sleep(100);
                critSrc = Cleaner.Last == null ? "" : Cleaner.Last.Source;
                Check(critSrc == "Auto/Gentle", "Auto policy: Critical + in a game → only the Gentle plan, not Deep (" + critSrc + ")");

                // Commit charge: alert only, no cleanup
                string alert = null; Action<string> h = delegate(string m) { alert = m; };
                Auto.Alert += h;
                MemSnap hiCommit = Snap(64, 40, 92, 0);
                CleanReport b2 = Cleaner.Last;
                Auto.Tick(hiCommit, desk, none, 400); Auto.Tick(hiCommit, desk, none, 404);
                Auto.Alert -= h;
                Check(alert != null && alert.Contains("Commit charge") && Cleaner.Last == b2, "Auto policy: commit charge too high → alert only, no cleanup triggered");
            }
            finally
            {
                Config.Dir = savedDir; Config.Cur = nowCfg;
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static MemSnap Real(double totalGB, double limitGB, double commitGB)
        {
            MemSnap s = new MemSnap();
            s.Total = (ulong)(totalGB * 1073741824.0); s.Avail = s.Total / 2;
            s.CommitLimit = (ulong)(limitGB * 1073741824.0); s.CommitTotal = (ulong)(commitGB * 1073741824.0);
            s.Standby = 2UL * 1073741824UL; s.Free = 256UL * 1048576UL; s.CountersOk = true; s.Level = 0; s.Handles = 1941606;
            return s;
        }

        static ProcRow Row(string name, int pid)
        {
            ProcRow r = new ProcRow(); r.Name = name; r.Pid = pid; r.CreateTime = 1; r.WS = 100UL << 20; r.Commit = 200UL << 20; r.Handles = 500; r.Threads = 5;
            return r;
        }

        // Logic self-tests for the newer features
        static void Logic2(List<ProcRow> rows)
        {
            P(""); P("== Newer features (handles / commit calibration / I/O & affinity / runaway / GPU / settings) ==");
            const ulong GB = 1073741824UL;

            // ---- Commit charge risk calibration (pure functions) ----
            MemSnap a = Real(64, 161, 150.9);            // 93.6%, a case actually seen in the wild
            CommitRisk.Apply(a, true, 181 * GB, 6.5, 0);
            Check(a.CommitLevel <= 1 && a.ExpandBytes >= 16 * GB, "Commit calibration: system-managed page file + plenty of disk + only 6.5% actually used → 93.6% is not a risk (level " + a.CommitLevel + ", can grow by " + Fmt.Bytes(a.ExpandBytes) + ")");
            MemSnap b = Real(64, 161, 150.9);
            CommitRisk.Apply(b, false, 181 * GB, 6.5, 0);
            Check(b.CommitLevel == 3 && b.ExpandBytes == 0, "Commit calibration: fixed-size page file → the same 93.6% is still rated dangerous (level " + b.CommitLevel + ")");
            MemSnap c1 = Real(64, 161, 150.9);
            CommitRisk.Apply(c1, true, 181 * GB, 6.5, 5.0);
            Check(c1.CommitLevel == 2 && c1.CommitEtaMin > 1.5 && c1.CommitEtaMin < 2.6 && c1.CommitEtaExpMin > 15 && c1.CommitEtaExpMin < 30,
                "Commit calibration: growth +5GB/min → current limit reached in about " + c1.CommitEtaMin.ToString("0.0") + " min, with expansion in about " + c1.CommitEtaExpMin.ToString("0.0") + " min → warning level");
            MemSnap c2 = Real(64, 161, 150.9);
            CommitRisk.Apply(c2, true, 181 * GB, 6.5, 14.0);
            Check(c2.CommitLevel == 3, "Commit calibration: growth +14GB/min, under 10 min even with expansion → danger level");
            MemSnap c3 = Real(64, 161, 100);
            CommitRisk.Apply(c3, false, 181 * GB, 6.5, 0.01);
            Check(c3.CommitEtaMin < 0 && c3.CommitLevel == 0, "Commit calibration: almost no growth → no time to exhaustion given (" + c3.CommitLevel + ")");
            MemSnap c4 = Real(64, 161, 100);
            CommitRisk.Apply(c4, false, 5 * GB, 80, 0.5);
            Check(c4.CommitEtaMin > 100 && c4.CommitEtaMin < 130, "Commit calibration: time to exhaustion = headroom / growth (" + c4.CommitEtaMin.ToString("0") + " min)");

            // ---- Diagnosis texts ----
            List<ProcRow> rs = new List<ProcRow>();
            ProcRow arm = Row("VendorService.exe", 6780); arm.Handles = 1471401; arm.HandleHog = true; rs.Add(arm);
            ProcRow py = Row("python.exe", 91820); py.Commit = 23UL * GB; py.Delta60 = (long)(3.2 * GB); rs.Add(py);
            ProcRow lk = Row("leaky.exe", 1234); lk.Handles = 52000; lk.HandleLeak = true; lk.HandleSlope = 310; rs.Add(lk);
            ProcRow spin = Row("batch.exe", 4321); spin.BusySecs = 3600; spin.CpuPct = 100.0 / Sys.Cores; rs.Add(spin);
            List<Advice> ad = Advisor.Build(a, rs);
            Check(ad.Exists(delegate(Advice x) { return x.Level == 1 && x.Text.Contains("Too many handles") && x.Text.Contains("VendorService") && x.Text.Contains("1.47 M") && x.Text.Contains("share of system total"); }), "Diagnosis: names the process with 1.47 M handles and gives its share of the system total");
            Check(ad.Exists(delegate(Advice x) { return x.Text.Contains("Handle leak") && x.Text.Contains("leaky.exe") && x.Text.Contains("310"); }), "Diagnosis: a handle leak comes with its growth rate");
            Check(ad.Exists(delegate(Advice x) { return x.Level == 0 && x.Text.Contains("not a risk") && x.Text.Contains("auto-expand"); }), "Diagnosis: high commit charge with headroom clearly says \"not a risk\" and why");
            Check(ad.Exists(delegate(Advice x) { return x.Text.Contains("last 60 s") && x.Text.Contains("python.exe") && x.Text.Contains("+3.2"); }), "Diagnosis: names the process that grew most in the last 60 s");
            Check(ad.Exists(delegate(Advice x) { return x.Text.Contains("Runaway background process") && x.Text.Contains("batch.exe"); }), "Diagnosis: background process pegging a core");
            MemSnap hot = Real(64, 161, 150.9); CommitRisk.Apply(hot, false, 181 * GB, 6.5, 0);
            List<Advice> ad2 = Advisor.Build(hot, rs);
            Check(ad2.Exists(delegate(Advice x) { return x.Level == 2 && x.Text.Contains("cannot lower"); }), "Diagnosis: with a fixed page file, the same data gives a severe commit charge alert");

            // ---- Settings round trip (new items) + old rule compatibility ----
            string savedDir = Config.Dir; Config savedCfg = Config.Cur;
            string tmpDir = Path.Combine(Path.GetTempPath(), "promus_selftest2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir); Config.Dir = tmpDir;
            try
            {
                Config c = new Config();
                c.RunawayAlert = false; c.RunawayMin = 7; c.GlobalHotkeys = false; c.ShowGpu = false; c.UseNvml = false; c.ShowPower = false; c.MiniFade = false;
                c.MiniShowVm = false; c.MiniShowPf = false; c.MiniShowGpu = false; c.MiniShowPower = false; c.MiniW = 333; c.MiniH = 444;
                c.ShowVramTop = false; c.VramMs = 6000; c.PowerMs = 5000; c.NvmlMs = 10000; c.ProcMs = 30000; c.HiddenMs = 10000; c.SampleMs = 5000;
                c.ShowThermal = false; c.ThermalMs = 5000; c.ShowFans = false; c.FanMs = 10000; c.MiniShowTemp = false;
                c.ShowIo = false; c.IoMs = 10000; c.SetOvHidden("hw", true); c.SetOvHidden("io", true);
                c.MiniShowCpu = false; c.MiniShowTop = false; c.MiniShowIo = false; c.MiniShowSys = false; c.MiniShowSpark = false; c.MiniTier = 2; c.MiniTierDrag = false; c.MiniTierHover = false;
                c.SetOvOrder(new List<string> { "hw", "now", "io" }); c.SetOvSize("hw", 2, 333); c.SetMiniOrder(new List<string> { "top", "pf" });
                ProcRule r = new ProcRule(); r.Name = "x.exe"; r.IoPrio = 2; r.Affinity = 3; r.MemPrio = 2; c.Rules.Add(r);
                Config.Cur = c; c.Save(); Config.Load();
                Config l = Config.Cur;
                Check(!l.RunawayAlert && l.RunawayMin == 7 && !l.GlobalHotkeys && !l.ShowGpu && !l.UseNvml && !l.ShowPower && !l.MiniFade && !l.MiniShowVm && !l.MiniShowPf && !l.MiniShowGpu && !l.MiniShowPower && l.MiniW == 333 && l.MiniH == 444, "Settings round trip: the 13 new switches/sizes");
                Check(!l.ShowVramTop && l.VramMs == 6000 && l.PowerMs == 5000 && l.NvmlMs == 10000 && l.ProcMs == 30000 && l.HiddenMs == 10000 && l.SampleMs == 5000, "Settings round trip: what is monitored and the refresh intervals (6 items)");
                Check(l.MatchPreset() == -1, "Monitoring preset: this custom set matches no preset");
                Check(!l.ShowIo && l.IoMs == 10000 && l.OvHideSet.Contains("hw") && l.OvHideSet.Contains("io") && l.OvHideSet.Count == 2, "Settings round trip: disk/network switch and interval, hidden Overview blocks (2)");
                Check(!l.MiniShowCpu && !l.MiniShowTop && !l.MiniShowIo && !l.MiniShowSys && !l.MiniShowSpark && l.MiniTier == 2 && !l.MiniTierDrag && !l.MiniTierHover, "Settings round trip: the mini window's 5 new display items, its form and the two auto switches");
                Check(!l.ShowThermal && l.ThermalMs == 5000 && !l.ShowFans && l.FanMs == 10000 && !l.MiniShowTemp, "Settings round trip: temperature/fan switches, intervals and the mini window temperature row (5 items)");
                int rsp, rsh; l.OvSize("hw", out rsp, out rsh);
                Check(l.OvOrderText == "hw,now,io" && rsp == 2 && rsh == 333 && l.MiniOrder()[0] == "top" && l.MiniOrder()[1] == "pf" && l.MiniOrder().Count == Config.MiniRowIds.Length, "Settings round trip: Overview block order and sizes, mini window row order");
                File.WriteAllText(Config.FilePath, "procms=1\r\nhiddenms=99999999\r\npowerms=5\r\nvramms=-3\r\n", System.Text.Encoding.UTF8);
                Config.Load();
                Check(Config.Cur.ProcMs == 2000 && Config.Cur.HiddenMs == 120000 && Config.Cur.PowerMs == 1000 && Config.Cur.VramMs == 1000, "Settings: out-of-range refresh intervals (too small/too large/negative) are clamped to the valid range");
                File.WriteAllText(Config.FilePath, "usenvml=0\r\n", System.Text.Encoding.UTF8);
                Config.Load();
                Check(Config.Cur.UseNvml && Config.Cur.ShowPower, "Settings: the old usenvml=0 no longer applies, power is on by default");
                Config.Cur = c; c.Save(); Config.Load(); l = Config.Cur;
                ProcRule lr = l.FindRule("x.exe");
                Check(lr != null && lr.IoPrio == 2 && lr.Affinity == 3 && lr.MemPrio == 2, "Settings round trip: rule I/O priority and CPU affinity");
                ProcRule old = ProcRule.FromLine("a.exe|3|2|1500|1|1|800");
                Check(old != null && old.MemPrio == 3 && old.TrimOverMB == 800 && old.IoPrio == 0 && old.Affinity == 0, "Settings compatibility: an old 7-field rule loads with the two new items set to \"No change\"");
            }
            finally { Config.Dir = savedDir; Config.Cur = savedCfg; try { Directory.Delete(tmpDir, true); } catch { } }

            // ---- I/O priority / affinity / rules (on the uniquely named test process) ----
            string probe; Process child = StartProbe(out probe);
            try
            {
                int pid = child.Id; string e;
                int io0 = ProcCtl.GetIoPrio(pid);
                Check(io0 == 2, "I/O priority: default is Normal (read " + io0 + ")");
                Check(ProcCtl.SetIoPrio(pid, 1, out e) && ProcCtl.GetIoPrio(pid) == 1, "I/O priority: set to Low and read back" + (e.Length > 0 ? "(" + e + ")" : ""));
                Check(ProcCtl.SetIoPrio(pid, 0, out e) && ProcCtl.GetIoPrio(pid) == 0, "I/O priority: set to Very low and read back" + (e.Length > 0 ? "(" + e + ")" : ""));
                Check(ProcCtl.SetIoPrio(pid, 2, out e) && ProcCtl.GetIoPrio(pid) == 2, "I/O priority: back to Normal and read back");

                Check(ProcCtl.GetAffPreset(pid) == 0, "Affinity: default = all cores (read " + ProcCtl.GetAffPreset(pid) + "; " + Sys.Cores + " logical cores in total)");
                string[] labels = ProcCtl.AffLabels();
                P("  Preset labels: " + string.Join(" | ", labels));
                for (int k = 1; k <= 3; k++)
                    Check(ProcCtl.SetAffinity(pid, k, out e) && ProcCtl.GetAffPreset(pid) == k, "Affinity: set to " + labels[k] + " and read back (mask 0x" + ProcCtl.AffMask(k).ToString("X") + ")" + (e.Length > 0 ? "(" + e + ")" : ""));
                Check(ProcCtl.SetAffinity(pid, 0, out e) && ProcCtl.GetAffPreset(pid) == 0, "Affinity: back to all cores");
                Check((ProcCtl.AffMask(1) & ProcCtl.AffMask(2)) == 0 && (ProcCtl.AffMask(1) | ProcCtl.AffMask(2)) == ProcCtl.AffMask(0), "Affinity: first half and second half don't overlap and together are exactly all cores");

                ProcRow pr = new ProcRow(); pr.Pid = pid; pr.Name = "promus_test_probe.exe";
                ProcRule rule = new ProcRule(); rule.Name = pr.Name; rule.IoPrio = 2; rule.Affinity = 3;   // I/O=Low, CPU affinity=Second half
                string msg = ProcCtl.ApplyRule(pr, rule);
                Check(msg != null && ProcCtl.GetIoPrio(pid) == 1 && ProcCtl.GetAffPreset(pid) == 2, "Rule: apply I/O=Low + CPU affinity=Second half → reads back the same");
                string dm = ProcCtl.Demote(pid);
                Check(ProcCtl.GetIoPrio(pid) == 1 && dm.Contains("I/O priority"), "Demote to background: includes I/O priority → Low");
                string rs2 = ProcCtl.Restore(pid);
                Check(ProcCtl.GetIoPrio(pid) == 2 && ProcCtl.GetAffPreset(pid) == 0, "Restore defaults: I/O priority back to Normal, CPU affinity back to all cores");
            }
            finally { try { child.Kill(); } catch { } child.Dispose(); try { File.Delete(probe); } catch { } }

            // ---- GPU (VRAM) ----
            Stopwatch sw = Stopwatch.StartNew();
            Gpu.Init(); long tInit = sw.ElapsedMilliseconds;
            if (!Gpu.Ok) P("  [skip] this machine has no readable GPU Adapter Memory counters");
            else
            {
                sw.Restart(); ulong used = 0; for (int i = 0; i < 20; i++) used = Gpu.ReadUsed(); double tUsed = sw.Elapsed.TotalMilliseconds / 20;
                sw.Restart(); Dictionary<int, ulong> per = Gpu.ReadPerProcess(); double tPer = sw.Elapsed.TotalMilliseconds;
                P("  VRAM total " + Fmt.Bytes(Gpu.Total) + ", used " + Fmt.Bytes(used) + "; per process " + per.Count + " items");
                P("  Timing: init " + tInit + "ms; read used " + tUsed.ToString("0.00") + "ms/read; read per process " + tPer.ToString("0.0") + "ms/read");
                Check(Gpu.Total >= (1UL << 30), "VRAM: total read from the registry: " + Fmt.Bytes(Gpu.Total));
                Check(used > 0 && used <= Gpu.Total, "VRAM: used amount is between 0 and the total (" + Fmt.Bytes(used) + ")");
                Check(per.Count > 0, "VRAM: per-process usage read (" + per.Count + " processes)");
                // Measure consistency: the sum of per-process Local should be close to the used amount the GPU itself reports (the Dedicated measure would give about 1.7x)
                ulong sumPer = 0, maxPer = 0; foreach (ulong v in per.Values) { sumPer += v; if (v > maxPer) maxPer = v; }
                ulong used2 = Gpu.ReadUsed();
                if (used2 >= 500UL << 20)
                    Check(sumPer >= used2 / 2 && sumPer <= used2 + used2 / 2, "VRAM measure: per-process sum " + Fmt.Bytes(sumPer) + " is close to adapter used " + Fmt.Bytes(used2) + " (±50% allowed; the two reads are not at the same instant)");
                else P("  [skip] less than 500MB of VRAM in use, so the consistency check means little (used " + Fmt.Bytes(used2) + ", per-process sum " + Fmt.Bytes(sumPer) + ")");
                Check(maxPer <= Gpu.Total, "VRAM measure: no single process exceeds the GPU total (max " + Fmt.Bytes(maxPer) + ")");
            }
            // Ranking: merge by app name, drop entries under 8MB, use the PID when the name is unknown
            {
                Dictionary<int, ulong> gp = new Dictionary<int, ulong>();
                gp[1] = 300UL << 20; gp[2] = 200UL << 20; gp[3] = 1UL * GB; gp[4] = 2UL << 20; gp[99] = 50UL << 20;
                List<ProcRow> gr = new List<ProcRow>();
                ProcRow p1 = Row("chrome.exe", 1), p2 = Row("chrome.exe", 2), p3 = Row("python.exe", 3), p4 = Row("tiny.exe", 4);
                gr.Add(p1); gr.Add(p2); gr.Add(p3); gr.Add(p4);
                List<GpuUse> tp = Gpu.TopFrom(gp, gr, 5, 8UL << 20);
                Check(tp.Count == 3 && tp[0].Name == "python.exe" && tp[0].Bytes == 1UL * GB, "VRAM ranking: the biggest app comes first (python.exe 1 GB)");
                Check(tp.Count >= 2 && tp[1].Name == "chrome.exe" && tp[1].Count == 2 && tp[1].Bytes == 500UL << 20, "VRAM ranking: same-name processes merged (chrome ×2 = 500 MB)");
                Check(tp.Count == 3 && tp[2].Name == "PID 99", "VRAM ranking: processes without a name are shown by PID");
                Check(!tp.Exists(delegate(GpuUse x) { return x.Name == "tiny.exe"; }), "VRAM ranking: entries under 8 MB are left out");
                Check(Gpu.TopText(tp, 2, true) == "python 1.00 GB · chrome×2 500 MB", "VRAM ranking: text format (\"" + Gpu.TopText(tp, 2, true) + "\")");
                Check(Gpu.TopFrom(null, gr, 3, 0).Count == 0 && Gpu.TopFrom(new Dictionary<int, ulong>(), gr, 3, 0).Count == 0, "VRAM ranking: empty list when there is no data");
            }
            // ---- Overview block layout / mini window form thresholds / disk & network (pure functions + real readings) ----
            {
                Check(BlockHost.ColumnsFor(800) == 1 && BlockHost.ColumnsFor(900) == 2 && BlockHost.ColumnsFor(1450) == 3 && BlockHost.ColumnsFor(2000) == 4, "Block layout: column count follows the width (800→1 column, 900→2, 1450→3, 2000→4)");
                int chH;
                BlockPlan[] p1 = BlockHost.Plan(new int[] { 1, 1, 1 }, new int[] { 200, 200, 200 }, new bool[] { true, true, true }, 1000, 700, 10, 2, out chH);
                Check(p1[0].Col == 0 && p1[1].Col == 1 && p1[2].Col == 0 && p1[2].Y == 210 && p1[0].W == 495 && p1[1].X == 505, "Block layout: blocks go in order into the column that ends highest (block 3 goes back to column 1), column width (1000-10)/2");
                Check(chH == 700 && p1[0].H == 200 && p1[2].H == 490 && p1[1].H == 700, "Block layout: the bottom stretchable block of each column stretches to the window bottom, the ones above keep their default height (" + p1[0].H + " / " + p1[2].H + " / " + p1[1].H + ")");
                BlockPlan[] p2 = BlockHost.Plan(new int[] { 1, 1, 1 }, new int[] { 400, 400, 400 }, new bool[] { false, false, false }, 600, 500, 10, 1, out chH);
                Check(chH == 1220 && p2[0].H == 400 && p2[2].Y == 820, "Block layout: when they don't fit, blocks keep their heights and a scroll bar appears (content height " + chH + " > viewport 500)");
                BlockPlan[] p3 = BlockHost.Plan(new int[] { 1, 1 }, new int[] { 200, 200 }, new bool[] { false, true }, 400, 700, 10, 1, out chH);
                Check(p3[0].H == 200 && p3[1].H == 490 && chH == 700, "Block layout: only stretchable blocks are stretched down (fixed " + p3[0].H + ", stretchable " + p3[1].H + ")");
                BlockPlan[] p5 = BlockHost.Plan(new int[] { 1, 2, 1 }, new int[] { 200, 100, 150 }, new bool[] { false, false, false }, 1000, 300, 10, 2, out chH);
                Check(p5[1].Span == 2 && p5[1].W == 1000 && p5[1].X == 0 && p5[1].Y == 210 && p5[2].Y == 320 && p5[2].Col == 0, "Block layout: a card 2 columns wide spans both columns, placed below the lower of the two");
                BlockPlan[] p6 = BlockHost.Plan(new int[] { 3 }, new int[] { 100 }, new bool[] { false }, 500, 300, 10, 2, out chH);
                Check(p6[0].Span == 1 && p6[0].W == 500, "Block layout: a width larger than the column count is capped at the column count (a single block fills the row)");
                BlockPlan[] p7 = BlockHost.Plan(new int[] { 1, 1, 2 }, new int[] { 100, 300, 100 }, new bool[] { false, false, true }, 1000, 800, 10, 2, out chH);
                Check(p7[2].Y == 310 && p7[2].H == 490, "Block layout: a stretchable two-column card at the bottom also stretches to the window bottom (" + p7[2].H + ")");
                BlockPlan[] p8 = BlockHost.Plan(new int[] { 1, 1, 2 }, new int[] { 100, 300, 100 }, new bool[] { true, false, false }, 1000, 800, 10, 2, out chH);
                Check(p8[0].H == 300 && p8[2].Y == 310, "Block layout: when a two-column card lands on the lower line, the shorter stretchable card above stretches down to fill the gap (" + p8[0].H + ")");
                bool noOverlap = true;
                int[] sp4 = { 1, 2, 1, 1, 1, 2, 1, 1, 1, 3, 1 };
                BlockPlan[] p4 = BlockHost.Plan(sp4, new int[] { 190, 250, 166, 260, 172, 190, 190, 320, 230, 200, 300 }, new bool[] { true, true, false, true, false, true, true, true, true, false, true }, 1500, 800, 12, 3, out chH);
                for (int i = 0; i < p4.Length; i++) for (int j = i + 1; j < p4.Length; j++)
                {
                    Rectangle ri = new Rectangle(p4[i].X, p4[i].Y, p4[i].W, p4[i].H), rj = new Rectangle(p4[j].X, p4[j].Y, p4[j].W, p4[j].H);
                    if (ri.IntersectsWith(rj)) noOverlap = false;
                }
                bool inside = true; foreach (BlockPlan bp in p4) if (bp.X < 0 || bp.X + bp.W > 1500 || bp.Y + bp.H > chH) inside = false;
                Check(noOverlap && inside, "Block layout: 11 blocks (some 2 or 3 columns wide) in 3 columns, no overlaps, nothing out of bounds (content height " + chH + ")");

                // Order and size settings
                string[] ids = { "now", "trend", "map", "diag" };
                List<string> od = Config.Ordered("diag,xx,NOW,diag", ids);
                Check(string.Join(",", od.ToArray()) == "diag,now,trend,map", "Block order: saved order kept; unknown ones dropped, duplicates removed, case-insensitive, missing ones appended in default order (" + string.Join(",", od.ToArray()) + ")");
                Check(string.Join(",", Config.Ordered("", ids).ToArray()) == "now,trend,map,diag", "Block order: nothing saved = default order");
                Config os = new Config(); os.SetOvSize("hw", 2, 320); os.SetOvSize("trend", 1, 250);
                int osp, osh; os.OvSize("hw", out osp, out osh);
                Check(osp == 2 && osh == 320 && os.OvSizeText == "hw:2:320,trend:1:250", "Block size: column span and height are stored (\"" + os.OvSizeText + "\")");
                os.SetOvSize("trend", 1, 0); os.OvSize("trend", out osp, out osh);
                Check(osp == 1 && osh == 0 && os.OvSizeText == "hw:2:320", "Block size: back to default (1 column, default height) removes it from the settings");
                Check(Config.ParseSizes("a:9:99999,b:x:-5,bad,c:2").Count == 2 && Config.ParseSizes("a:9:99999")["a"][0] == 4 && Config.ParseSizes("a:9:99999")["a"][1] == 2000 && Config.ParseSizes("b:x:-5")["b"][0] == 1, "Block size: out-of-range values are clamped (columns 1~4, height 0~2000), malformed entries are skipped");
                Check(string.Join(",", new Config().MiniOrder().ToArray()) == string.Join(",", Config.MiniRowIds), "Mini window row order: default = the original priority");

                // Headline: priority, button, the numbers when all is well
                MemSnap h0 = new MemSnap(); h0.Total = 64 * GB; h0.Avail = 40 * GB; h0.CommitLimit = 100 * GB; h0.CommitTotal = 50 * GB; h0.Level = 0; h0.CpuUtil = 18; h0.CpuTempC = 63; h0.VramTotal = 16 * GB; h0.VramUsed = 4 * GB; h0.GpuTempC = 47;
                HeadInfo hi0 = Headline.Build(h0, new List<ProcRow>(), null, null, DateTime.Now);
                Check(hi0.Level == 0 && hi0.Text == "All good" && hi0.Action.Length == 0 && hi0.Sub.Contains("CPU 18% 63°C") && hi0.Sub.Contains("VRAM 25%"), "Headline: says 'All good' when nothing is wrong, with the key numbers on the line below (" + hi0.Sub + ")");
                MemSnap h1 = new MemSnap(); h1.Total = 64 * GB; h1.Avail = 3 * GB; h1.CommitLimit = 100 * GB; h1.CommitTotal = 85 * GB; h1.Level = 2;
                List<ProcRow> hr = new List<ProcRow>(); ProcRow hp = Row("chrome.exe", 7); hp.WS = 8 * GB; hr.Add(hp); ProcRow hq = Row("chrome.exe", 8); hq.WS = 1 * GB; hr.Add(hq);
                HeadInfo hi1 = Headline.Build(h1, hr, null, null, DateTime.Now);
                Check(hi1.Level == 2 && hi1.Text.StartsWith("Memory tight") && hi1.Kind == "clean" && hi1.Action == "Smart clean" && hi1.Sub.Contains("chrome ×2") && hi1.More == 1, "Headline: tight memory ranks above high commit charge, the button is 'Smart clean', the biggest app is named (" + hi1.Sub + ")");
                h1.Level = 3; HeadInfo hi2 = Headline.Build(h1, hr, null, null, DateTime.Now);
                Check(hi2.Level == 3 && hi2.Text.StartsWith("Memory critical"), "Headline: memory critical = red");
                MemSnap h3 = new MemSnap(); h3.Total = 64 * GB; h3.Avail = 40 * GB; h3.CommitLimit = 100 * GB; h3.CommitTotal = 50 * GB; h3.VramTotal = 16 * GB; h3.VramUsed = 15 * GB;
                List<GpuUse> hg = new List<GpuUse>(); GpuUse gu = new GpuUse(); gu.Name = "python.exe"; gu.Count = 1; gu.Bytes = 13 * GB; hg.Add(gu);
                HeadInfo hi3 = Headline.Build(h3, new List<ProcRow>(), hg, null, DateTime.Now);
                Check(hi3.Text.StartsWith("VRAM nearly full") && hi3.Kind == "gpu" && hi3.Sub.Contains("python"), "Headline: VRAM ≥90% → 'View GPU', names the biggest user (" + hi3.Sub + ")");
                MemSnap h4 = new MemSnap(); h4.Total = 64 * GB; h4.Avail = 40 * GB; h4.CommitLimit = 100 * GB; h4.CommitTotal = 50 * GB; h4.CpuTempC = 99;
                HeadInfo hi4 = Headline.Build(h4, new List<ProcRow>(), null, null, DateTime.Now);
                Check(hi4.Kind == "perf" && hi4.Text.Contains("99°C") && hi4.Text.Contains("throttling"), "Headline: CPU 99°C → 'View hardware' (" + hi4.Text + ")");
                CleanReport hcr = new CleanReport(); hcr.Time = DateTime.Now.AddSeconds(-5); hcr.Before = new MemSnap(); hcr.Before.Avail = 10 * GB; hcr.After = new MemSnap(); hcr.After.Avail = 12 * GB; hcr.Source = "Manual/Smart";
                HeadInfo hi5 = Headline.Build(h0, new List<ProcRow>(), null, hcr, DateTime.Now);
                Check(hi5.Text.StartsWith("Just cleaned") && hi5.Sub.StartsWith("+2.00 GB"), "Headline: for 20 s after a cleanup it shows the result (" + hi5.Text + " " + hi5.Sub + ")");
                HeadInfo hi6 = Headline.Build(h0, new List<ProcRow>(), null, hcr, DateTime.Now.AddSeconds(30));
                Check(hi6.Text == "All good", "Headline: after 20 s it is back to the usual headline");
                ProcRow lkp = Row("leaky.exe", 9); lkp.Leak = true; lkp.LeakSlope = 12; lkp.Commit = 3 * GB;
                HeadInfo hi7 = Headline.Build(h0, new List<ProcRow> { lkp }, null, null, DateTime.Now);
                Check(hi7.Kind == "proc-leak" && hi7.Text.Contains("leaky.exe"), "Headline: suspected leak → 'View processes', sorted by leak");

                // Checklist that can be reordered by dragging
                ReorderList rl = new ReorderList(); int oc = 0; string cid = ""; bool cv = false;
                rl.OrderChanged += delegate { oc++; }; rl.CheckChanged += delegate(string id, bool v) { cid = id; cv = v; };
                rl.SetItems(new List<ReorderList.Item> { new ReorderList.Item("a", "A", true), new ReorderList.Item("b", "B", false), new ReorderList.Item("c", "C", true) });
                rl.MoveItem("c", 0);
                Check(string.Join(",", rl.Order().ToArray()) == "c,a,b" && oc == 1, "Reorder list: drag c to the top → c,a,b, notified once");
                rl.MoveItem("c", 0); Check(oc == 1, "Reorder list: dragging it back to the same place does not notify");
                rl.Toggle("b"); Check(cid == "b" && cv && rl.IsChecked("b"), "Reorder list: one click toggles the check");
                rl.Dispose();

                Config oh = new Config(); oh.SetOvHidden("hw", true); oh.SetOvHidden("io", true); oh.SetOvHidden("hw", true);
                Check(oh.OvHideSet.Contains("hw") && oh.OvHideSet.Contains("io") && oh.OvHideSet.Count == 2, "Block switches: the hidden set has no duplicates");
                oh.SetOvHidden("hw", false);
                Check(!oh.OvHideSet.Contains("hw") && oh.OvHideText == "io", "Block switches: showing it again removes it from the set and the text (\"" + oh.OvHideText + "\")");

                // Top processes (merge + sort + filter)
                List<ProcRow> tr = new List<ProcRow>();
                ProcRow t1 = Row("chrome.exe", 1), t2 = Row("chrome.exe", 2), t3 = Row("Code.exe", 3), t4 = Row("idle.exe", 4);
                t1.WS = 300UL << 20; t2.WS = 200UL << 20; t3.WS = 400UL << 20; t4.WS = 10UL << 20; t1.CpuPct = 2.0; t2.CpuPct = 1.5; t3.CpuPct = 0.4; t4.CpuPct = 0.0;
                tr.Add(t1); tr.Add(t2); tr.Add(t3); tr.Add(t4);
                List<TopItem> tm1, tc1; MainForm.TopLists(tr, 64UL * GB, 3, out tm1, out tc1);
                Check(tm1.Count == 3 && tm1[0].Name == "chrome.exe" && tm1[0].Count == 2 && tm1[1].Name == "Code.exe", "Top processes: same-name merged, sorted by memory (chrome ×2, 500 MB in total, comes first)");
                Check(tc1.Count == 2 && tc1[0].Name == "chrome.exe" && Math.Abs(tc1[0].Frac - Math.Min(1.0, 3.5 * Sys.Cores / 100.0)) < 0.001, "Top processes: CPU sorted by total, under 0.3% left out (" + tc1.Count + " items)");

                // Mini window form thresholds (same idea as Stilla's drag-to-reshape)
                Check(MiniForm.DragTier(300, 420) == 0 && MiniForm.DragTier(300, 150) == 1 && MiniForm.DragTier(200, 400) == 1 && MiniForm.DragTier(300, 40) == 2 && MiniForm.DragTier(60, 60) == 3, "Mini window form thresholds: Panel / Mini panel / Island / Bubble");
                Check(MiniForm.NextTier(300, 210, 1) == 1 && MiniForm.NextTier(300, 222, 1) == 0 && MiniForm.NextTier(300, 150, 0) == 1, "Mini window form hysteresis: growing needs 14 more to switch, shrinking switches at once");
                Check(MiniForm.NextTier(300, 60, 3) == 2 && MiniForm.NextTier(300, 74, 3) == 1 && MiniForm.NextTier(80, 80, 3) == 3, "Mini window form hysteresis: dragging a Bubble outward, (300,60) is still Island because of hysteresis, (300,74) becomes Mini panel, (80,80) stays Bubble");

                Check(IoStats.Rate(-1) == "—" && IoStats.Rate(512) == "512 B/s" && IoStats.Rate(2048) == "2 KB/s" && IoStats.Rate(5 * 1048576.0) == "5.0 MB/s" && IoStats.Rate(50 * 1048576.0) == "50 MB/s", "Disk/network rate text (\"" + IoStats.Rate(5 * 1048576.0) + "\" / \"" + IoStats.Rate(2048) + "\")");
                Check(Uptime.Text(3UL * 86400000UL + 4UL * 3600000UL) == "3 d 4 h" && Uptime.Text(5UL * 3600000UL + 12UL * 60000UL) == "5 h 12 min" && Uptime.Text(12UL * 60000UL) == "12 min", "Uptime text");
                bool haveDisk = false, haveNet = false;
                try { haveDisk = PerformanceCounterCategory.Exists("PhysicalDisk"); haveNet = PerformanceCounterCategory.Exists("Network Interface"); } catch { }
                if (haveDisk)
                {
                    IoStats.Read(); System.Threading.Thread.Sleep(1200);
                    IoReading ir = IoStats.Read();
                    P("  Disk/network: " + (ir == null ? "-" : "read " + IoStats.Rate(ir.DiskReadBps) + " write " + IoStats.Rate(ir.DiskWriteBps) + " busy " + ir.DiskBusyPct.ToString("0") + "% · network ↓" + IoStats.Rate(ir.NetRecvBps) + " ↑" + IoStats.Rate(ir.NetSentBps) + " (" + ir.NetName + ")"));
                    Check(ir != null && ir.DiskReadBps >= 0 && ir.DiskWriteBps >= 0 && ir.DiskBusyPct >= 0 && ir.DiskBusyPct <= 100, "Disk throughput: read/write rates and busy time read (0~100%)");
                    if (haveNet) Check(ir != null && ir.NetRecvBps >= 0 && ir.NetSentBps >= 0 && ir.NetName.Length > 0, "Network throughput: receive/send rates of the busiest adapter read (" + (ir == null ? "" : ir.NetName) + ")");
                    Stopwatch iw = new Stopwatch(); double ioMs = 0; int inn = 40;
                    for (int i = 0; i < inn; i++) { iw.Reset(); iw.Start(); IoStats.Read(); iw.Stop(); ioMs += iw.Elapsed.TotalMilliseconds; System.Threading.Thread.Sleep(20); }
                    P("  Read time (per read): disk + network throughput " + (ioMs / inn).ToString("0.00") + " ms (several times slower when the machine is busy)");
                    Check(ioMs / inn < 100, "Disk/network read cost: no single read is pathologically slow");
                }
                else P("  [skip] no \"PhysicalDisk\" counters");
                Check(Uptime.Ms() > 60000UL, "Uptime: read " + Uptime.Text(Uptime.Ms()));
            }            // ---- Monitoring presets (pure functions) ----
            {
                Config pc0 = new Config();
                Check(pc0.MatchPreset() == 1, "Monitoring preset: default settings = Balanced");
                for (int pi = 0; pi < Config.PresetNames.Length; pi++) { Config pc = new Config(); pc.ApplyPreset(pi); Check(pc.MatchPreset() == pi, "Monitoring preset: '" + Config.PresetNames[pi] + "' applied, then recognized again"); }
                Config pcs = new Config(); pcs.ApplyPreset(2);
                pcs.VramMs = 30000;     // The ranking is off, so its interval must not affect the match
                pcs.NvmlMs = 1000;      // NVML is off too
                Check(pcs.MatchPreset() == 2, "Monitoring preset: changing the interval of an item that is off still matches 'Light'");
                pcs.ProcMs = 5000; Check(pcs.MatchPreset() == -1, "Monitoring preset: changing an item that is on (process table interval) makes it Custom");
                Config pcb = new Config(); pcb.UseNvml = false; Check(pcb.MatchPreset() == -1, "Monitoring preset: NVML off in Balanced → Custom");
                Config pcr = new Config(); pcr.ApplyPreset(0);
                Check(pcr.ProcMs == 2000 && pcr.SampleMs == 1000 && pcr.UseNvml && pcr.ShowVramTop && pcr.ShowFans && pcr.FanMs == 1000, "Monitoring preset: Real-time = everything on (fans every 1 s), process table every 2 s");
                Config pcsv = new Config(); pcsv.ApplyPreset(2);
                Check(pcsv.SampleMs == 2000 && !pcsv.ShowVramTop && !pcsv.UseNvml && pcsv.ProcMs == 10000 && pcsv.HiddenMs == 10000 && !pcsv.ShowFans && pcsv.ThermalMs == 5000, "Monitoring preset: Light = 2 s base, ranking/GPU power/fans off, temperature 5 s, process table/tray 10 s");
            }
            // ---- Temperature / fans / per core (pure functions) ----
            {
                Check(AsusFans.Decode(0x00010028) == 4000, "Fan decode: 0x00010028 → 4000 rpm (low 16 bits × 100)");
                Check(AsusFans.Decode(0xFFFFFFFE) == -1 && AsusFans.Decode(0xFFFFFFFF) == -1, "Fan decode: firmware returns \"not supported\" (0xFFFFFFFE) → unreadable, not treated as 0 rpm");
                Check(AsusFans.Decode(0x00010000) == 0, "Fan decode: device present, speed 0 → stopped (0 rpm)");
                Check(AsusFans.Decode(0x00000000) == -1, "Fan decode: neither present nor spinning → unreadable");
                Check(AsusFans.Decode(0x0001FFFF) == -1, "Fan decode: absurdly large value (>20000 rpm) → treated as unreadable, no fake number shown");
                Check(Nvml.ThrottleText(0) == "None (full speed)" && Nvml.ThrottleText(0x1).Contains("Idle") && !Nvml.ThrottleActive(0x1), "GPU throttle reason: 0 = full speed, 0x1 = Idle (not throttling)");
                ulong thr = 0x4C;        // Value seen on a user's machine in the last second before power loss: SW power cap + HW slowdown + HW thermal slowdown
                Check(Nvml.ThrottleActive(thr) && Nvml.ThrottleText(thr) == "SW power cap + HW slowdown + HW thermal slowdown", "GPU throttle reason: 0x4C decodes to \"" + Nvml.ThrottleText(thr) + "\"");
                Check(Thermal.CpuLevel(75) == 0 && Thermal.CpuLevel(92) == 2 && Thermal.CpuLevel(99) == 3, "Temperature level: CPU 75°C normal / 92°C high / 99°C near the throttling point");
                Check(Thermal.GpuLevel(60, 87) == 0 && Thermal.GpuLevel(78, 87) == 2 && Thermal.GpuLevel(85, 87) == 3, "Temperature level: the GPU is judged against its own slowdown point (87°C)");
                MemSnap tm = new MemSnap(); tm.CpuTempC = 98.6; tm.GpuTempC = 47; tm.GpuTempSlowC = 87; tm.Fan1Rpm = 4000; tm.Fan2Rpm = 3800;
                string tmain, tsub; int tlv; Thermal.RowText(tm, out tmain, out tsub, out tlv);
                Check(tmain == "CPU 99°C · GPU 47°C" && tsub == "Fans 4000 / 3800 rpm" && tlv == 3, "Temperature row text: \"" + tmain + "\" / \"" + tsub + "\" (level " + tlv + ")");
                MemSnap tn = new MemSnap(); string a1, a2; int a3; Thermal.RowText(tn, out a1, out a2, out a3);
                Check(a1 == "" && a2 == "", "Temperature row text: empty when nothing was read (the row is hidden)");
                double[] mu, mf;
                Cores.Merge(new double[] { 10, 30, 100, 50 }, new double[] { 4000, 4200, 5000, 5000 }, new int[][] { new int[] { 0, 1 }, new int[] { 2, 3 } }, out mu, out mf);
                Check(mu.Length == 2 && Math.Abs(mu[0] - 20) < 0.01 && Math.Abs(mu[1] - 75) < 0.01 && Math.Abs(mf[0] - 4100) < 0.01, "Per-core merge: 4 logical processors merged into 2 physical cores by topology (20% / 75%, 4100 MHz)");
                Cores.Merge(new double[] { 10, 250 }, new double[] { 1000, 2000 }, null, out mu, out mf);
                Check(mu.Length == 2 && mu[1] == 100, "Per-core merge: without topology, one cell per logical processor, usage capped at 100");
                if (!Sys.IsAdmin)
                {
                    int[] fr; bool okf = AsusFans.Read(out fr);
                    // Non-ASUS machine: the reason is "ASUS boards only" (the interface is not touched either); ASUS machine: the reason is that administrator rights are needed
                    bool whyOk = AsusFans.IsAsusBoard() ? AsusFans.Status.Contains("administrator") : AsusFans.Status.StartsWith("ASUS boards only");
                    Check(!okf && fr[0] == -1 && whyOk && AsusFans.Reads == 0, "Fans: without administrator rights the ASUS interface is not touched and a reason is given (\"" + AsusFans.Status + "\")");
                    // The System.Management path only returns data as administrator; without it we at least verify that the assembly loads and the WMI class name resolves to "access denied" (not class-not-found or a crash), and measure its memory cost
                    Process me3 = Process.GetCurrentProcess();
                    Func<long> priv3 = delegate { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); me3.Refresh(); return me3.PrivateMemorySize64; };
                    long wb0 = priv3(); string wmiWhy = "";
                    try { AsusWmi.Query(AsusFans.Ids); } catch (Exception wex) { wmiWhy = wex.GetType().Name + ": " + wex.Message; }
                    long wb1 = priv3();
                    P("  ASUS WMI (non-admin) result: " + wmiWhy + "; private memory after loading System.Management and connecting to WMI " + ((wb1 - wb0) >= 0 ? "+" : "") + ((wb1 - wb0) / 1048576.0).ToString("0.0") + " MB");
                    Check(wmiWhy.Length > 0 && !wmiWhy.Contains("NullReference") && !wmiWhy.Contains("TypeLoad") && !wmiWhy.Contains("FileNotFound"), "Fans: without administrator rights the WMI path throws a permission/access error (" + wmiWhy + "), the assembly and class names are fine");
                }
                else P("  [skip] running as administrator, \"non-admin does not touch the interface\" is not tested");
            }
            // ---- Temperature / per core: real readings ----
            {
                bool haveTz = false, haveCpu = false;
                try { haveTz = PerformanceCounterCategory.Exists("Thermal Zone Information"); } catch { }
                try { haveCpu = PerformanceCounterCategory.Exists("Processor Information"); } catch { }
                if (haveTz)
                {
                    double tmax; double[] tz;
                    bool okz = Thermal.ReadZones(out tmax, out tz);
                    P("  CPU thermal zones: " + (tz == null ? "-" : string.Join(" / ", Array.ConvertAll(tz, delegate(double x) { return x.ToString("0.0"); }))) + " °C");
                    Check(okz && tmax > 15 && tmax < 125 && tz.Length >= 1, "CPU temperature: thermal zone reads " + tmax.ToString("0.0") + "°C (between 15 and 125°C)");
                }
                else P("  [skip] no \"Thermal Zone Information\" counters");
                int[][] grp = CpuTopo.Groups();
                if (grp != null)
                {
                    int covered = 0; bool sane = true; foreach (int[] g2 in grp) { covered += g2.Length; if (g2.Length < 1 || g2.Length > 2) sane = false; }
                    P("  CPU topology: physical cores " + grp.Length + ", logical processors " + covered + " (environment reports " + Environment.ProcessorCount + ")");
                    Check(sane && covered == Environment.ProcessorCount, "CPU topology: each physical core has 1~2 logical processors, total = logical processor count");
                }
                else P("  [skip] CPU topology unavailable");
                if (haveCpu)
                {
                    Cores.Read();
                    System.Threading.Thread.Sleep(1200);
                    CoreReading cr0 = Cores.Read();
                    Check(cr0 != null && cr0.LogUtil.Length == Environment.ProcessorCount, "Per core: read " + (cr0 == null ? 0 : cr0.LogUtil.Length) + " logical processors' usage/clock");
                    if (cr0 != null)
                    {
                        bool freqOk = true, utilOk = true;
                        for (int i = 0; i < cr0.LogFreq.Length; i++) { if (cr0.LogFreq[i] < 400 || cr0.LogFreq[i] > 8000) freqOk = false; if (cr0.LogUtil[i] < 0 || cr0.LogUtil[i] > 400) utilOk = false; }
                        Check(freqOk && utilOk && cr0.FreqMHz > 400 && cr0.FreqMHz < 8000, "Per core: clock " + cr0.FreqMHz.ToString("0") + " MHz (overall) and every core within a sane range, no absurd usage values");
                        if (grp != null) { double[] gu, gf; Cores.Merge(cr0.LogUtil, cr0.LogFreq, grp, out gu, out gf); Check(gu.Length == grp.Length, "Per core: after merging, " + gu.Length + " physical cores"); }
                    }
                }
                else P("  [skip] no \"Processor Information\" counters");
                // Time per temperature + per-core read (timed in-process, only the read itself)
                if (haveTz && haveCpu)
                {
                    Stopwatch tw = new Stopwatch(); double zMs = 0, cMs = 0; int tn2 = 60;
                    for (int i = 0; i < tn2; i++)
                    {
                        double zz; double[] zl; tw.Reset(); tw.Start(); Thermal.ReadZones(out zz, out zl); tw.Stop(); zMs += tw.Elapsed.TotalMilliseconds;
                        tw.Reset(); tw.Start(); Cores.Read(); tw.Stop(); cMs += tw.Elapsed.TotalMilliseconds;
                        System.Threading.Thread.Sleep(20);
                    }
                    P("  Read time (per read): CPU thermal zones " + (zMs / tn2).ToString("0.00") + " ms · per-core usage/clock " + (cMs / tn2).ToString("0.00") + " ms (each once per second; several times slower when the machine is busy)");
                    Check(zMs / tn2 < 100 && cMs / tn2 < 100, "Temperature/per-core read cost: no single read is pathologically slow");
                }
                bool haveEm2 = false; try { haveEm2 = PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                if (haveEm2 && grp != null)
                {
                    double q0, q1;
                    Power.ReadCpu(out q0, out q1); System.Threading.Thread.Sleep(1200); bool okc2 = Power.ReadCpu(out q0, out q1);
                    double[] cw = Power.CoreW; double sumw = 0; int okn = 0;
                    if (cw != null) foreach (double w in cw) if (w >= 0) { sumw += w; okn++; }
                    P("  Per-core power: " + (cw == null ? "-" : cw.Length + " cores, total " + sumw.ToString("0.0") + " W"));
                    Check(okc2 && cw != null && cw.Length == grp.Length && okn == cw.Length, "Per-core power: RAPL core count " + (cw == null ? 0 : cw.Length) + " and physical core count " + grp.Length + " match");
                    Check(cw != null && q1 >= 0 && Math.Abs(sumw - q1) < Math.Max(1.0, q1 * 0.02), "Per-core power: sum of cores " + sumw.ToString("0.0") + " W and \"cores total\" " + q1.ToString("0.0") + " W agree");
                }
            }            // ---- Power: system/other computation (pure functions) + real readings ----
            {
                // Resident memory cost of each monitor: measure private bytes after a forced GC (WS alone would count garbage not yet collected and jump up and down)
                if (PerformanceCounterCategory.Exists("Energy Meter"))
                {
                    Process me = Process.GetCurrentProcess();
                    Func<long> priv = delegate { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); me.Refresh(); return me.PrivateMemorySize64; };
                    double k0, k1; long mm0 = priv();
                    for (int i = 0; i < 4; i++) { Power.ReadCpu(out k0, out k1); System.Threading.Thread.Sleep(300); }
                    long mm1 = priv(); long mm2 = mm1;
                    bool nv = Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0;
                    if (nv) { Nvml.Init(); int w0, w1, w2, w3; for (int i = 0; i < 4; i++) { Nvml.Read(out w0, out w1, out w2, out w3); System.Threading.Thread.Sleep(100); } mm2 = priv(); }
                    P("  Resident memory (private bytes after a forced GC): baseline " + (mm0 >> 20) + " MB → after reading the CPU power counters " + ((mm1 - mm0) >= 0 ? "+" : "") + ((mm1 - mm0) / 1048576.0).ToString("0.0") + " MB"
                        + (nv ? " → after also loading NVML " + ((mm2 - mm1) >= 0 ? "+" : "") + ((mm2 - mm1) / 1048576.0).ToString("0.0") + " MB" : ""));
                }
                MemSnap pm = new MemSnap(); pm.BatKnown = true; pm.BatPresent = true; pm.BatDischarging = true; pm.AcOnline = false; pm.BatRateW = -80; pm.CpuW = 40; pm.GpuPowerW = 20;
                Power.Compose(pm);
                Check(Math.Abs(pm.SysW - 80) < 0.01 && Math.Abs(pm.OtherW - 20) < 0.01, "Power: on battery, System = discharge rate 80 W, Other = 80 - 40 - 20 = 20 W");
                pm.GpuPowerW = -1; Power.Compose(pm);
                Check(pm.SysW == 80 && pm.OtherW < 0, "Power: with GPU power unavailable only System is given, no made-up \"Other\"");
                pm.GpuPowerW = 60; pm.CpuW = 50; Power.Compose(pm);
                Check(pm.OtherW == 0, "Power: when CPU+GPU exceed the system reading (not the same instant), Other is 0, not negative");
                pm.AcOnline = true; pm.GpuPowerW = 20; pm.CpuW = 40; Power.Compose(pm);
                Check(pm.SysW < 0 && pm.OtherW < 0 && Power.BatText(pm).Contains("battery assist"), "Power: when plugged in, battery discharge is not system power, so System is not shown (\"" + Power.BatText(pm) + "\")");
                MemSnap pa = new MemSnap(); pa.BatKnown = true; pa.BatPresent = true; pa.AcOnline = true; pa.BatPct = 82; pa.CpuW = 36.6; pa.GpuPowerW = 24; Power.Compose(pa);
                string pmain, psub; Power.RowText(pa, out pmain, out psub);
                Check(pmain == "CPU 37 W · GPU 24 W" && psub == "Plugged in · battery 82% not charging", "Power: compact card text (\"" + pmain + "\" / \"" + psub + "\")");
                pa.BatCharging = true; pa.BatRateW = 45; Check(Power.BatText(pa) == "Plugged in · charging 45 W", "Power: plugged in and charging shows the charging power");
                Check(Power.SectionNote(pa).Contains("unavailable"), "Power: when plugged in, the chart block title says system power is unavailable (\""+ Power.SectionNote(pa) + "\")");
                MemSnap pb = new MemSnap(); pb.BatKnown = true; pb.BatPresent = true; pb.BatDischarging = true; pb.BatRateW = -55; pb.CpuW = 30; pb.GpuPowerW = 10; Power.Compose(pb);
                Check(Power.SectionNote(pb) == "System 55 W · Other 15 W" && Power.SectionNote(pa).Contains("Plugged in"), "Power: chart block title note (\"" + Power.SectionNote(pb) + "\")");
                Check(!Power.Any(new MemSnap()) && Power.Any(pa), "Power: no power row when nothing was read");
                MemSnap pu = new MemSnap(); pu.CpuW = 30; string umain, usub; Power.RowText(pu, out umain, out usub);
                Check(umain == "CPU 30 W" && usub == "", "Power: with \"CPU power and battery\" off (battery not read), no false claims like \"No battery\" (\"" + usub + "\")");

                BatInfo bi = Power.ReadBattery();
                if (bi.Present)
                {
                    Check(bi.Pct >= 0 && bi.Pct <= 100 && bi.MaxMWh > 0 && bi.RemMWh <= bi.MaxMWh * 1.2, "Battery: charge read " + bi.Pct + "%(" + bi.RemMWh + "/" + bi.MaxMWh + " mWh)");
                    Check(!(bi.Charging && bi.Discharging), "Battery: the charging and discharging flags are never both true");
                    Check(bi.Ac || bi.Discharging || bi.RateW == 0, "Battery: discharging when unplugged");
                    P("  Battery now: " + (bi.Ac ? "Plugged in" : "On battery") + " charging=" + bi.Charging + " discharging=" + bi.Discharging + " power=" + bi.RateW.ToString("0.0") + " W");
                }
                else P("  [skip] no battery, battery reading checks do not apply");
                double pk, cr;
                bool haveEm = false;
                try { haveEm = PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                if (haveEm)
                {
                    Power.ReadCpu(out pk, out cr);                    // The first read only sets the baseline
                    System.Threading.Thread.Sleep(1300);
                    bool okc = Power.ReadCpu(out pk, out cr);
                    P("  CPU package power " + pk.ToString("0.0") + " W, cores total " + cr.ToString("0.0") + " W");
                    Check(okc && pk > 1 && pk < 400, "CPU power: package power read within a sane range (" + pk.ToString("0.0") + " W)");
                    Check(cr < 0 || (cr <= pk + 0.01 && cr >= 0), "CPU power: cores total does not exceed package power (" + cr.ToString("0.0") + " ≤ " + pk.ToString("0.0") + ")");
                }
                else P("  [skip] this machine has no \"Energy Meter\" counters, CPU power unavailable");
                // Time per read (this is the extra cost of showing power)
                if (haveEm)
                {
                    Stopwatch bw = new Stopwatch(); int bn = 100; double cpuMs = 0, worst = 0;
                    for (int i = 0; i < bn; i++)
                    {
                        bw.Reset(); bw.Start(); Power.ReadCpu(out pk, out cr); bw.Stop();       // Time only the read itself, not the Sleep
                        cpuMs += bw.Elapsed.TotalMilliseconds; worst = Math.Max(worst, bw.Elapsed.TotalMilliseconds);
                        System.Threading.Thread.Sleep(20);
                    }
                    double perCpu = cpuMs / bn;
                    bw.Reset(); bw.Start(); for (int i = 0; i < bn; i++) Power.ReadBattery(); double perBat = bw.Elapsed.TotalMilliseconds / bn;
                    double perNv = -1;
                    if (Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0) Nvml.Init();
                    if (Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0 && Nvml.Available)
                    { int nvA, nvB, nvC, nvD; bw.Reset(); bw.Start(); for (int i = 0; i < bn; i++) Nvml.Read(out nvA, out nvB, out nvC, out nvD); perNv = bw.Elapsed.TotalMilliseconds / bn; }
                    P("  Read time (per read): CPU energy counters " + perCpu.ToString("0.00") + " ms, slowest " + worst.ToString("0.0") + " ms (once per second) · battery " + perBat.ToString("0.000") + " ms (every 3 s) · NVML " + (perNv < 0 ? "not measured" : perNv.ToString("0.00") + " ms (every 2 s)"));
                    Check(perCpu < 100 && perBat < 5, "Power read cost: no single read is pathologically slow (about 2~3 ms when idle; 10-50 ms when the machine is busy, so the threshold is relaxed to 100 ms)");
                }
            }
            // ---- Snapshot compare (pure functions) ----
            SnapAll sa = new SnapAll(); sa.Time = DateTime.Now; sa.Mem = Real(64, 161, 100);
            SnapAll sb = new SnapAll(); sb.Time = sa.Time; sb.Mem = Real(64, 161, 110);
            Action<SnapAll, string, ulong, ulong> add = delegate(SnapAll sn, string nm, ulong ws, ulong cm)
            { SnapProc sp = new SnapProc(); sp.Name = nm; sp.WS = ws; sp.Commit = cm; sp.Handles = 100; sn.Procs.Add(sp); };
            add(sa, "chrome.exe", 500UL << 20, 600UL << 20); add(sa, "chrome.exe", 500UL << 20, 600UL << 20);
            add(sa, "notepad.exe", 50UL << 20, 60UL << 20); add(sa, "gone.exe", 300UL << 20, 400UL << 20);
            add(sb, "chrome.exe", 500UL << 20, 600UL << 20); add(sb, "chrome.exe", 500UL << 20, 600UL << 20); add(sb, "chrome.exe", 500UL << 20, 600UL << 20);
            add(sb, "notepad.exe", 52UL << 20, 62UL << 20); add(sb, "game.exe", 8UL * GB, 9UL * GB);
            List<DiffRow> df = Snapshots.Diff(sa, sb, 32UL << 20);
            DiffRow gm = df.Find(delegate(DiffRow x) { return x.Name == "game.exe"; });
            DiffRow ch = df.Find(delegate(DiffRow x) { return x.Name == "chrome.exe"; });
            DiffRow go = df.Find(delegate(DiffRow x) { return x.Name == "gone.exe"; });
            Check(df.Count > 0 && df[0].Name == "game.exe" && gm.CountA == 0 && gm.DWs == (long)(8UL * GB), "Snapshot compare: the new game.exe comes first, change +8 GB");
            Check(ch != null && ch.CountA == 2 && ch.CountB == 3 && ch.DWs == (500L << 20), "Snapshot compare: same-name processes merged (chrome ×2 → ×3, working set +500 MB)");
            Check(go != null && go.CountB == 0 && go.DWs == -(300L << 20), "Snapshot compare: exited processes are listed too (-300 MB)");
            Check(!df.Exists(delegate(DiffRow x) { return x.Name == "notepad.exe"; }), "Snapshot compare: processes that changed by less than 32 MB are filtered out");
            bool sorted = true; for (int i = 1; i < df.Count; i++) if (df[i - 1].Score < df[i].Score) sorted = false;
            Check(sorted, "Snapshot compare: sorted by change, largest first");

            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0)
            {
                Nvml.Init();
                int w, mhz, tc, ut; bool okr = Nvml.Read(out w, out mhz, out tc, out ut);
                P("  NVML: available=" + Nvml.Available + "  power " + w + "W  clock " + mhz + "MHz  temperature " + tc + "°C  utilization " + ut + "%");
                Check(Nvml.Available && okr && w > 0 && mhz > 0, "NVML: power/clock read");
            }
        }

        // End-to-end leak detection: start a child process that keeps eating memory, shorten the sampling interval and see whether it is detected
        static void LeakE2E()
        {
            P(""); P("== Leak detection end-to-end ==");
            double s0 = ProcessTable.SampleEveryS; int m0 = ProcessTable.MinSamples; double g0 = ProcessTable.MinGrowthMB;
            ProcessTable.SampleEveryS = 0.5; ProcessTable.MinSamples = 8; ProcessTable.MinGrowthMB = 20;
            Process leaker = null, steady = null, hleaker = null, spinner = null;
            // Write the log to a temp folder so the test processes' alerts don't end up in the user's log
            string savedDir2 = Config.Dir; Config.Dir = Path.Combine(Path.GetTempPath(), "promus_selftest3_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Config.Dir);
            string runawayMsg = null; Action<string> onRun = delegate(string m) { if (m.Contains("PID " + (spinner == null ? -1 : spinner.Id) + ")")) runawayMsg = m; };
            try
            {
                ProcessStartInfo psiH = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -Command \"$l = New-Object System.Collections.ArrayList; while ($true) { [void]$l.Add((New-Object System.Threading.ManualResetEvent $false)); Start-Sleep -Milliseconds 15 }\"");
                psiH.CreateNoWindow = true; psiH.UseShellExecute = false;
                hleaker = Process.Start(psiH);
                ProcessStartInfo psiS = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"while ($true) { }\"");
                psiS.CreateNoWindow = true; psiS.UseShellExecute = false;
                spinner = Process.Start(psiS);
                Watch.ThresholdSecs = 5; Watch.Runaway += onRun;
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -Command \"$l = New-Object System.Collections.ArrayList; while ($true) { [void]$l.Add((New-Object byte[] 4MB)); Start-Sleep -Milliseconds 300 }\"");
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                leaker = Process.Start(psi);
                ProcessStartInfo psi2 = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep 60\"");
                psi2.CreateNoWindow = true; psi2.UseShellExecute = false;
                steady = Process.Start(psi2);
                bool leakFlagged = false, steadyFlagged = false, handleFlagged = false, spinBusy = false; double slope = 0, hslope = 0, spinSecs = 0; long delta60 = 0, steadyDelta = 0;
                Stopwatch sw = Stopwatch.StartNew();
                Config.Cur.LeakMBPerMin = 3;
                while (sw.Elapsed.TotalSeconds < 25)
                {
                    List<ProcRow> rows = Sampler.I.RefreshProcsNow();
                    foreach (ProcRow r in rows)
                    {
                        if (r.Pid == leaker.Id) { slope = r.LeakSlope; delta60 = r.Delta60; if (r.Leak) leakFlagged = true; }
                        if (r.Pid == steady.Id) { steadyDelta = r.Delta60; if (r.Leak || r.HandleLeak) steadyFlagged = true; }
                        if (r.Pid == hleaker.Id) { hslope = r.HandleSlope; if (r.HandleLeak) handleFlagged = true; }
                        if (r.Pid == spinner.Id) { spinSecs = r.BusySecs; if (r.BusySecs >= 4) spinBusy = true; }
                    }
                    Watch.Tick(rows, new FgInfo(), sw.Elapsed.TotalSeconds);
                    if (leakFlagged && handleFlagged && runawayMsg != null && sw.Elapsed.TotalSeconds > 8) break;
                    Thread.Sleep(600);
                }
                P("Slope of the allocating process " + slope.ToString("0") + " MB/min; handle growth " + hslope.ToString("0") + "/min; full-core time " + spinSecs.ToString("0.0") + " s");
                Check(leakFlagged, "The memory-eating child process is flagged as a suspected leak (took " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s)");
                Check(!steadyFlagged, "The steady control child process is not flagged by mistake (neither memory leak nor handle leak)");
                Check(delta60 > 50L * 1048576, "60 s growth: allocating process +" + (delta60 / 1048576) + " MB");
                // A new process grows by itself in its first seconds (loading modules), so we only require "much smaller than the leaking process"
                Check(Math.Abs(steadyDelta) < 100L * 1048576 && Math.Abs(steadyDelta) < delta60 / 2, "60 s growth: control process (" + (steadyDelta / 1048576) + " MB) much smaller than the leaking process (" + (delta60 / 1048576) + " MB)");
                Check(handleFlagged && hslope > 100, "The handle-creating child process is flagged as a handle leak (growth " + hslope.ToString("0") + "/min)");
                Check(spinBusy, "The busy-loop child process is recognized as a runaway background process (total " + spinSecs.ToString("0.0") + " s)");
                Check(runawayMsg != null, "Runaway alert: fired with a 5 s threshold — " + (runawayMsg == null ? "not fired" : runawayMsg.Substring(0, Math.Min(60, runawayMsg.Length)) + "…"));
            }
            finally
            {
                try { if (leaker != null) leaker.Kill(); } catch { }
                try { if (steady != null) steady.Kill(); } catch { }
                try { if (hleaker != null) hleaker.Kill(); } catch { }
                try { if (spinner != null) spinner.Kill(); } catch { }
                Watch.Runaway -= onRun; Watch.ThresholdSecs = -1;
                try { Directory.Delete(Config.Dir, true); } catch { }
                Config.Dir = savedDir2;
                ProcessTable.SampleEveryS = s0; ProcessTable.MinSamples = m0; ProcessTable.MinGrowthMB = g0;
            }
        }
    }
}
