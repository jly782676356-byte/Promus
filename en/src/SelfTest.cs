using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Promus
{
    // Command-line self-test: Promus.exe --selftest [output file] [--ops] [--deep]
    // No dialogs: writes the results to a text file, to verify the underlying data and controls when nobody is watching the UI
    internal static partial class SelfTest
    {
        static StringBuilder sb = new StringBuilder();
        static int fails;
        static bool leakE2E;
        static void P(string s) { sb.AppendLine(s); }
        static void Check(bool ok, string what)
        {
            if (!ok) fails++;
            P((ok ? "  [pass] " : "  [FAIL] ") + what);
        }

        public static int Run(string[] args)
        {
            string outPath = Path.Combine(Config.Dir, "selftest.txt");
            for (int i = 0; i < args.Length; i++)
                if (args[i] == "--selftest" && i + 1 < args.Length && !args[i + 1].StartsWith("--")) outPath = args[i + 1];
            bool ops = Array.IndexOf(args, "--ops") >= 0;
            bool deep = Array.IndexOf(args, "--deep") >= 0;
            bool trim = Array.IndexOf(args, "--trim") >= 0;
            leakE2E = Array.IndexOf(args, "--leak") >= 0;
            try { if (Demo.On) DemoBody(); else Body(ops, deep, trim); }      // Demo mode: checks only the fake data (see Demo.cs), never touches the real machine
            catch (Exception ex) { P("Self-test exception: " + ex); fails++; }
            PublicRelease();        // SelfTest3.cs
            P(""); P(fails == 0 ? "=== ALL PASSED ===" : "=== " + fails + " FAILED ===");
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
            return fails == 0 ? 0 : 1;
        }

        static void Body(bool ops, bool deep, bool trim)
        {
            P("== Environment ==");
            P("OS: " + Environment.OSVersion.VersionString + "  64-bit process=" + Environment.Is64BitProcess + "  logical cores=" + Sys.Cores);
            P("Administrator=" + Sys.IsAdmin + "  SeProfileSingleProcess=" + Sys.PrivProfile + "  SeIncreaseQuota=" + Sys.PrivQuota + "  SeDebug=" + Sys.PrivDebug);

            P(""); P("== Memory snapshot ==");
            Sampler.I.InitCounters();
            Thread.Sleep(1100);
            MemSnap s = Sampler.I.Capture();
            P("Performance counters available=" + s.CountersOk);
            P("Total " + Fmt.Bytes(s.Total) + "  available " + Fmt.Bytes(s.Avail) + " (" + s.AvailPct.ToString("0.0") + "%)  used " + s.UsedPct.ToString("0.0") + "%");
            P("In use " + Fmt.Bytes(s.InUse) + "  modified " + Fmt.Bytes(s.Modified) + "  standby " + Fmt.Bytes(s.Standby)
                + " (core " + Fmt.Bytes(s.StandbyCore) + " / normal " + Fmt.Bytes(s.StandbyNormal) + " / reserve " + Fmt.Bytes(s.StandbyReserve) + ")  free " + Fmt.Bytes(s.Free));
            P("Commit " + Fmt.Bytes(s.CommitTotal) + " / " + Fmt.Bytes(s.CommitLimit) + " (" + s.CommitPct.ToString("0.0") + "%)  peak " + Fmt.Bytes(s.CommitPeak));
            P("System cache " + Fmt.Bytes(s.SystemCache) + "  kernel paged pool " + Fmt.Bytes(s.KernelPaged) + "  nonpaged pool " + Fmt.Bytes(s.KernelNonpaged));
            P("Handles " + s.Handles + "  processes " + s.Processes + "  threads " + s.Threads);
            P("Paging: PagesInput " + s.PagesInput.ToString("0.0") + "/s  PageReads " + s.PageReads.ToString("0.0") + "/s  PageFaults " + s.PageFaults.ToString("0")+ "/s");
            P("Pressure: " + s.LevelText + " —— " + s.Reason);
            Check(s.Total > 0 && s.Avail > 0 && s.Avail <= s.Total, "Physical memory total/available are plausible");
            Check(s.CommitLimit >= s.Total, "Commit limit ≥ physical memory");
            if (s.CountersOk)
            {
                ulong sum = s.InUse + s.Modified + s.Standby + s.Free;
                double diff = Math.Abs((double)sum - (double)s.Total) / s.Total;
                Check(diff < 0.01, "Parts add up to the total (deviation " + (diff * 100).ToString("0.00") + "%)");
                double availDiff = Math.Abs((double)(s.Standby + s.Free) - (double)s.Avail) / s.Total;
                Check(availDiff < 0.02, "Standby + free ≈ available (deviation " + (availDiff * 100).ToString("0.00") + "% of total)");
            }

            P(""); P("== Process table parsing (checked against System.Diagnostics.Process) ==");
            Sampler.I.RefreshProcsNow();
            Thread.Sleep(2000);
            List<ProcRow> rows = Sampler.I.RefreshProcsNow();
            Check(rows != null && rows.Count > 20, "Processes parsed: " + (rows == null ? 0 : rows.Count));
            List<ProcRow> byWs = new List<ProcRow>(rows);
            byWs.Sort(delegate(ProcRow a, ProcRow b) { return b.WS.CompareTo(a.WS); });
            P("Working set top 8:");
            for (int i = 0; i < Math.Min(8, byWs.Count); i++)
            {
                ProcRow r = byWs[i];
                P("  " + r.Name.PadRight(26) + " PID " + r.Pid.ToString().PadLeft(6) + "  WS " + Fmt.Bytes(r.WS).PadLeft(9) + "  private WS " + Fmt.Bytes(r.PrivWS).PadLeft(9)
                    + "  commit " + Fmt.Bytes(r.Commit).PadLeft(9) + "  handles " + r.Handles + "  threads " + r.Threads + "  CPU " + r.CpuPct.ToString("0.0") + "%");
            }
            int cmp = 0, good = 0;
            for (int i = 0; i < byWs.Count && cmp < 12; i++)
            {
                ProcRow r = byWs[i];
                try
                {
                    using (Process p = Process.GetProcessById(r.Pid))
                    {
                        long ws = p.WorkingSet64, pm = p.PrivateMemorySize64;
                        cmp++;
                        bool wsOk = Math.Abs(ws - (long)r.WS) <= Math.Max(50L << 20, (long)(0.25 * ws));
                        bool pmOk = Math.Abs(pm - (long)r.Commit) <= Math.Max(50L << 20, (long)(0.25 * pm));
                        bool nameOk = string.Equals(p.ProcessName + ".exe", r.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.ProcessName, r.Name, StringComparison.OrdinalIgnoreCase);
                        bool thOk = Math.Abs(p.Threads.Count - r.Threads) <= 3;
                        if (wsOk && pmOk && nameOk && thOk) good++;
                        else P("    mismatch: " + r.Name + " PID " + r.Pid + " WS(" + Fmt.Bytes((ulong)ws) + " vs " + Fmt.Bytes(r.WS) + ") commit(" + Fmt.Bytes((ulong)pm) + " vs " + Fmt.Bytes(r.Commit) + ") threads(" + p.Threads.Count + " vs " + r.Threads + ") name(" + p.ProcessName + ")");
                    }
                }
                catch { }
            }
            Check(cmp >= 5 && good >= cmp - 1, "Cross-check with the Process class: " + good + "/" + cmp + " processes agree on name/working set/commit/threads");
            ProcessTableSelfCheck(rows);

            P(""); P("== Foreground window ==");
            int fp; bool full; FgProbe.Query(out fp, out full);
            string fn = ""; foreach (ProcRow r in rows) if (r.Pid == fp) fn = r.Name;
            P("Foreground PID " + fp + " (" + fn + ")  fullscreen=" + full);

            P(""); P("== Protection levels ==");
            Check(Protect.IsCritical("lsass.exe") && Protect.IsCritical("System") && !Protect.IsCritical("chrome.exe"), "Critical processes recognized");
            Check(Protect.IsUiSensitive("explorer.exe"), "UI-sensitive processes recognized");

            Logic(rows);
            Logic2(rows);
            GpuPrefTests();
            if (ops) Ops(rows, deep, trim);
            if (leakE2E) LeakE2E();
        }

        static void ProcessTableSelfCheck(List<ProcRow> rows)
        {
            int self = 0;
            foreach (ProcRow r in rows) if (r.Pid == Sys.SelfPid) self++;
            Check(self == 1, "Process table contains our own PID " + Sys.SelfPid);
        }

        static void Ops(List<ProcRow> rows, bool deep, bool trim)
        {
            P(""); P("== Per-process controls (on a temporary child process) ==");
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping -n 60 127.0.0.1 > nul");
            psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process child = Process.Start(psi);
            Thread.Sleep(600);
            int pid = child.Id;
            string e;
            P("Target: cmd.exe PID " + pid);
            P("Initial: memory priority=" + ProcCtl.GetMemPrio(pid) + " CPU priority index=" + ProcCtl.GetPriIndex(pid) + " Efficiency mode=" + ProcCtl.GetEco(pid));
            Check(ProcCtl.GetMemPrio(pid) == 5, "Default memory priority is 5");

            Check(ProcCtl.SetMemPrio(pid, 2, out e) && ProcCtl.GetMemPrio(pid) == 2, "Set memory priority=2 and read it back" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetPriIndex(pid, 1, out e) && ProcCtl.GetPriIndex(pid) == 1, "Set CPU priority=Below normal and read it back" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetEco(pid, 1, out e) && ProcCtl.GetEco(pid) == 1, "Turn Efficiency mode on and read it back" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetEco(pid, 2, out e) && ProcCtl.GetEco(pid) == 2, "Turn Efficiency mode off (force full speed) and read it back" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetEco(pid, 0, out e) && ProcCtl.GetEco(pid) == 0, "Return Efficiency mode to the system default and read it back" + (e.Length > 0 ? "(" + e + ")" : ""));

            ulong mn, mx; uint fl;
            Check(ProcCtl.SetWsMax(pid, 40UL << 20, false, out e) && ProcCtl.GetWsLimit(pid, out mn, out mx, out fl) && mx == (40UL << 20), "Set a 40MB soft limit and read it back" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetWsMax(pid, 60UL << 20, true, out e) && ProcCtl.GetWsLimit(pid, out mn, out mx, out fl) && (fl & 0x4) != 0, "Set a 60MB hard limit and read back the flag" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.ClearWsLimit(pid, out e) && ProcCtl.GetWsLimit(pid, out mn, out mx, out fl) && (fl & 0x5) == 0, "Hard-limit flag cleared after removing the limit" + (e.Length > 0 ? "(" + e + ")" : ""));
            long freed = ProcCtl.Trim(pid);
            Check(freed >= 0, "Trim working set (freed about " + (freed < 0 ? 0 : freed / 1024) + " KB)");
            P("Demote: " + ProcCtl.Demote(pid));
            P("Restore: " + ProcCtl.Restore(pid));
            Check(ProcCtl.GetMemPrio(pid) == 5 && ProcCtl.GetPriIndex(pid) == 2 && ProcCtl.GetEco(pid) == 0, "After restoring defaults, all three are back to default");
            Check(ProcCtl.Kill(pid, out e), "End process");
            child.WaitForExit(2000);
            Check(child.HasExited, "Process has really exited");
            child.Dispose();

            P(""); P("== Protection blocking ==");
            ProcRule rr = new ProcRule(); rr.Name = "lsass.exe"; rr.MemPrio = 1;
            ProcRow fake = new ProcRow(); fake.Pid = 99999; fake.Name = "lsass.exe";
            Check(ProcCtl.ApplyRule(fake, rr) == null, "Applying a rule to a critical process is refused");

            P(""); P("== Cleanup engine ==");
            List<ProcRow> cands = Cleaner.TrimCandidates(false);
            P("Trim candidates: " + cands.Count + " (threshold " + Config.Cur.TrimMinMB + "MB):");
            for (int i = 0; i < Math.Min(5, cands.Count); i++) P("  " + cands[i].Name + " PID " + cands[i].Pid + " WS " + Fmt.Bytes(cands[i].WS) + " CPU " + cands[i].CpuPct.ToString("0.0") + "%");
            Check(!cands.Exists(delegate(ProcRow r) { return r.Pid == Sys.SelfPid || r.Name == "explorer.exe" || r.Name == "dwm.exe"; }), "Candidates exclude ourselves/explorer/dwm");
            int fp; bool fs; FgProbe.Query(out fp, out fs);
            Check(!cands.Exists(delegate(ProcRow r) { return r.Pid == fp; }), "Candidates exclude the current foreground process");

            for (int w = 0; w < 100 && Cleaner.Busy; w++) Thread.Sleep(100);
            // By default background processes are not really trimmed (that causes page file writes); --trim includes them. --deep adds the system-wide operations
            List<CleanOp> plan = new List<CleanOp>();
            plan.Add(CleanOp.StandbyLow);
            if (trim) plan.Add(CleanOp.TrimBackground);
            if (deep) { plan.Add(CleanOp.FileCache); plan.Add(CleanOp.ModifiedList); }
            P("Operations run this time: " + string.Join(", ", plan.ConvertAll<string>(delegate(CleanOp o) { return Cleaner.OpName(o); }).ToArray()));
            CleanReport rep = Cleaner.Run(plan, "Self-test", false, false);
            Check(rep != null, "Cleanup finished");
            if (rep != null)
            {
                P("Took " + rep.TotalMs + "ms  available " + Fmt.Bytes(rep.Before.Avail) + " → " + Fmt.Bytes(rep.After.Avail) + " (" + Fmt.Signed(rep.AvailDelta) + ")");
                P("Standby " + Fmt.Bytes(rep.Before.Standby) + " → " + Fmt.Bytes(rep.After.Standby) + "  modified " + Fmt.Bytes(rep.Before.Modified) + " → " + Fmt.Bytes(rep.After.Modified));
                foreach (OpResult r in rep.Ops) P("  " + Cleaner.OpName(r.Op).PadRight(14) + (r.Ok ? " OK " : (r.Skipped ? " skipped " : " failed ")) + r.Ms + "ms  " + r.Msg);
                if (Sys.IsAdmin) foreach (OpResult r in rep.Ops) Check(r.Ok, "Succeeds as administrator: " + Cleaner.OpName(r.Op));
            }
        }
    }
}
