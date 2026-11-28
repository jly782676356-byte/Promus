using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace Promus
{
    // Auto policy: condition + duration + cooldown + game guard. Off by default.
    // Key principle: cleaning can only relieve "low physical memory"; for a high commit charge (virtual memory commitments) cleaning does nothing, so that only raises an alert and takes no action.
    internal static class Auto
    {
        public static volatile string Status = "Off";
        public static event Action<CleanReport> Cleaned;
        public static event Action<string> Alert;

        static double lowSince = -1, lastRun = -1e9, commitSince = -1, lastAlert = -1e9, lastSkipLog = -1e9;

        public static double CooldownLeft(double now) { return Math.Max(0, lastRun + Config.Cur.AutoCooldownSec - now); }

        public static void Tick(MemSnap s, FgInfo fg, List<ProcRow> rows, double now)
        {
            Config c = Config.Cur;
            if (!c.AutoEnabled) { Status = "Off"; lowSince = -1; commitSince = -1; return; }

            // Commit charge too high: alert only (clearing caches cannot lower commit charge). Uses the calibrated level: no risk while the page file can auto-grow and is barely used
            if (s.CommitPct > c.AutoCommitPct && s.CommitLevel >= 2)
            {
                if (commitSince < 0) commitSince = now;
                if (now - commitSince >= c.AutoHoldSec && now - lastAlert >= c.AutoCooldownSec)
                {
                    lastAlert = now;
                    string top = "";
                    List<ProcRow> sorted = new List<ProcRow>(rows);
                    sorted.Sort(delegate(ProcRow a, ProcRow b) { return b.Commit.CompareTo(a.Commit); });
                    for (int i = 0; i < Math.Min(3, sorted.Count); i++) top += (i > 0 ? ", " : "") + sorted[i].Name + " " + Fmt.Bytes(sorted[i].Commit);
                    string eta = s.CommitEtaMin >= 0 && s.CommitEtaMin < 180 ? " (about " + Math.Max(1, (int)s.CommitEtaMin) + " min to the limit at the current rate)" : "";
                    string msg = "Commit charge is at " + s.CommitPct.ToString("0") + "%" + eta + ". Clearing caches cannot relieve this. Biggest committers: " + top + ". Consider closing the ones you don't need, or enlarging the page file.";
                    Log.Warn(msg);
                    if (Alert != null) Alert(msg);
                }
            }
            else commitSince = -1;

            bool low = s.AvailPct < c.AutoAvailPct;
            if (!low) { lowSince = -1; Status = "Watching: available memory " + s.AvailPct.ToString("0") + "% ≥ threshold " + c.AutoAvailPct + "%"; return; }
            if (lowSince < 0) lowSince = now;      // Keep accumulating during the cooldown, so we can react right away if memory is still low when it ends
            double cool = CooldownLeft(now);
            if (cool > 0) { Status = "Cooling down, " + (int)cool + " s left (available memory still below the threshold)"; return; }
            double held = now - lowSince;
            if (held < c.AutoHoldSec) { Status = "Available memory low for " + (int)held + "/" + c.AutoHoldSec + " s"; return; }
            if (Cleaner.Busy) return;

            bool gaming = fg.Gaming;
            int prof = c.AutoProfile;
            if (gaming && c.GameGuard)
            {
                if (s.Level < 3)
                {
                    Status = "Game guard: full-screen/game in the foreground, holding off";
                    if (now - lastSkipLog > 300) { lastSkipLog = now; Log.Info("Game guard: available memory is low but the foreground app is full-screen/a game; skipping auto-clean this time"); }
                    return;
                }
                prof = 0;   // Even when critical, only do the gentlest background trim
            }
            lastRun = now; lowSince = -1;
            Status = "Auto-cleaning (" + Cleaner.ProfileName(prof) + ")…";
            int pf = prof; bool g = gaming;
            Thread t = new Thread(delegate()
            {
                CleanReport r = Cleaner.Run(Cleaner.Profile(pf), "Auto/" + Cleaner.ProfileName(pf), g, true);
                if (r != null && Cleaned != null) Cleaned(r);
            });
            t.IsBackground = true; t.Name = "Promus.AutoClean"; t.Start();
        }
    }

    // Process rules engine: applied once when a new process appears; "trim over limit" is rate-limited by an interval
    internal static class Rules
    {
        static readonly Dictionary<int, long> applied = new Dictionary<int, long>();
        static readonly Dictionary<int, double> lastTrim = new Dictionary<int, double>();
        static double lastPrune;

        public static void Apply(List<ProcRow> rows, double now)
        {
            Config c = Config.Cur;
            if (!c.RulesEnabled) return;
            Dictionary<string, ProcRule> map = new Dictionary<string, ProcRule>(StringComparer.OrdinalIgnoreCase);
            lock (c.Gate) { foreach (ProcRule r in c.Rules) map[r.Name] = r; }
            if (map.Count == 0) return;
            int fgPid = Sampler.I.Fg.Pid;
            foreach (ProcRow r in rows)
            {
                ProcRule rule;
                if (!map.TryGetValue(r.Name, out rule)) continue;
                if (Protect.IsCritical(r.Name)) continue;
                // Only touch processes in the current sign-in session, never system services (session 0) or other users' processes. Rules are stored in Promus.ini, which is writable without elevation,
                // while Promus often runs as administrator + SeDebugPrivilege: without this check, any program that can edit that file could use Promus to throttle services / security software
                if (r.Session != Sys.SessionId) continue;
                long ct;
                if (!applied.TryGetValue(r.Pid, out ct) || ct != r.CreateTime)
                {
                    applied[r.Pid] = r.CreateTime;
                    string msg = ProcCtl.ApplyRule(r, rule);
                    if (msg != null) Log.Info("Rule " + r.Name + " #" + r.Pid + ": " + msg);
                }
                if (rule.TrimOverMB > 0 && !r.Protected && !r.UiSensitive && !r.IsGame && r.Pid != fgPid
                    && r.WS > (ulong)rule.TrimOverMB * 1048576UL && r.IdleSecs >= 20)
                {
                    double lt;
                    if (!lastTrim.TryGetValue(r.Pid, out lt) || now - lt >= 120)
                    {
                        lastTrim[r.Pid] = now;
                        long f = ProcCtl.Trim(r.Pid);
                        if (f > 0) Log.Info("Rule trim " + r.Name + " #" + r.Pid + ": working set " + Fmt.Bytes(r.WS) + ", freed about " + Fmt.Bytes((ulong)f));
                    }
                }
            }
            if (now - lastPrune > 120)
            {
                lastPrune = now;
                HashSet<int> alive = new HashSet<int>();
                foreach (ProcRow r in rows) alive.Add(r.Pid);
                List<int> dead = new List<int>();
                foreach (int k in applied.Keys) if (!alive.Contains(k)) dead.Add(k);
                foreach (int k in dead) { applied.Remove(k); lastTrim.Remove(k); }
            }
        }
    }

    // Runaway process alert: alert once when a background process has pegged a core for longer than the threshold (alert only, no action)
    internal static class Watch
    {
        public static event Action<string> Runaway;
        public static double ThresholdSecs = -1;   // For the self-test: overrides the minutes from the config

        public static string Dur(double secs) { return secs >= 120 ? (secs / 60.0).ToString("0") + " min" : secs.ToString("0") + " s"; }
        static readonly HashSet<string> alerted = new HashSet<string>();
        static double lastPrune;

        public static void Tick(List<ProcRow> rows, FgInfo fg, double now)
        {
            Config c = Config.Cur;
            if (!c.RunawayAlert) return;
            double th = ThresholdSecs > 0 ? ThresholdSecs : c.RunawayMin * 60.0;
            foreach (ProcRow r in rows)
            {
                if (r.BusySecs < th) continue;
                if (r.Pid == fg.Pid || r.IsGame || r.Pid == Sys.SelfPid || Protect.IsCritical(r.Name)) continue;
                if (!alerted.Add(r.Pid + ":" + r.CreateTime)) continue;
                string msg = "Background process " + r.Name + " (PID " + r.Pid + ") has run flat out for about " + Dur(r.BusySecs) + ", using about "
                    + (r.CpuPct * Sys.Cores / 100.0).ToString("0.0") + " cores. If this is not a task you expected, you can demote or end it on the Processes page.";
                Log.Warn(msg);
                if (Runaway != null) Runaway(msg);
            }
            if (now - lastPrune > 300) { lastPrune = now; if (alerted.Count > 500) alerted.Clear(); }
        }
    }

    internal sealed class Advice
    {
        public int Level;      // 0 info/good 1 attention 2 serious
        public string Text;
        public Advice(int l, string t) { Level = l; Text = t; }
    }

    // "PC expert" text diagnosis: explains what is happening from the current data and says whether to clean
    internal static class Advisor
    {
        public static List<Advice> Build(MemSnap s, List<ProcRow> rows)
        {
            List<Advice> a = new List<Advice>();
            if (s == null) return a;
            string avail = Fmt.Bytes(s.Avail) + " (" + s.AvailPct.ToString("0") + "%)";

            switch (s.Level)
            {
                case 0:
                    a.Add(new Advice(0, "Memory plentiful: available " + avail + ". No need to clean now. The " + Fmt.Bytes(s.Standby)
                        + " in the standby list is programs and files Windows has cached for you; using them again from there is much faster than reading the disk, and clearing them only makes what you do next slower."));
                    break;
                case 1:
                    a.Add(new Advice(0, "Memory normal: available " + avail + ". Windows reclaims its cache by itself; no need to step in."));
                    break;
                case 2:
                    a.Add(new Advice(1, "Memory tight: available " + avail + ". Run 'Smart clean' and close big programs you don't need (see 'Biggest processes' below)."));
                    break;
                default:
                    a.Add(new Advice(2, "Critical memory shortage: only " + avail + " available. Run 'Smart clean' now; if that doesn't help, end the biggest process (Processes page)."));
                    break;
            }

            if (s.CountersOk && s.Level <= 1 && s.Free < 512UL * 1048576UL && s.Standby > 2UL * 1073741824UL)
                a.Add(new Advice(0, "Having only " + Fmt.Bytes(s.Free) + " of free memory ('Idle') is normal: Windows uses idle memory as cache (standby " + Fmt.Bytes(s.Standby)
                    + "). To judge whether you have enough memory, look at 'Available', not 'Idle'."));

            // ---- Commit charge: first the calibrated risk, then explain why ----
            double cp = s.CommitPct;
            string commitTop = TopBy(rows, true, 3);
            string etaText = s.CommitEtaMin >= 0 && s.CommitEtaMin < 180
                ? "Over the last 3 min, commit charge grew at about +" + s.CommitSlopeGBMin.ToString("0.0") + " GB/min; at this rate it reaches the current commit limit in " + Mins(s.CommitEtaMin) + "" : "";
            string commitNums = cp.ToString("0") + "% (" + Fmt.Bytes(s.CommitTotal) + " / " + Fmt.Bytes(s.CommitLimit) + ")";
            if (s.CommitLevel >= 2)
            {
                a.Add(new Advice(s.CommitLevel >= 3 ? 2 : 1, "Commit charge is at " + commitNums + (etaText.Length > 0 ? ". " + etaText : "")
                    + ". Even with physical memory to spare, running out of commit makes programs report 'out of memory'. Clearing caches cannot lower commit charge; the only fixes are closing the big committers (" + commitTop + ") or enlarging the page file."));
            }
            else if (cp >= 80)
            {
                a.Add(new Advice(0, "Commit charge " + commitNums + ", but this is not a risk right now: the page file is system-managed and can auto-expand by about " + Fmt.Bytes(s.ExpandBytes) + " (disk free: " + Fmt.Bytes(s.DiskFree)
                    + "), and only " + s.PagefileUsedPct.ToString("0") + "% of it is actually used (about " + Fmt.Bytes((ulong)(s.PagefileAlloc * s.PagefileUsedPct / 100.0)) + "). "
                    + (etaText.Length > 0 ? etaText + " (Windows will grow the page file before then). " : "") + "Biggest committers: " + commitTop + ". "));
            }
            else if (etaText.Length > 0 && s.CommitEtaMin < 90)
                a.Add(new Advice(1, etaText + ". "));

            if (s.VramTotal > 0 && s.VramUsed > 0 && (double)s.VramUsed / s.VramTotal >= 0.9)
            {
                string vt = Gpu.TopText(Sampler.I.GpuTop(3), 3, false);
                a.Add(new Advice(1, "VRAM used: " + Fmt.Bytes(s.VramUsed) + " / " + Fmt.Bytes(s.VramTotal) + " (" + (100.0 * s.VramUsed / s.VramTotal).ToString("0")
                    + "%)" + (vt.Length > 0 ? ", biggest users: " + vt : "") + ". When VRAM is full, games are forced to put data in system memory and may drop frames."));
            }

            if (s.HardFaultAvg >= 300 && s.AvailPct < 30)
                a.Add(new Advice(1, "Recent hard faults: about " + s.HardFaultAvg.ToString("0") + " pages/s while available memory is low: the system is constantly paging data in from disk. This is the memory pressure that actually causes stutter."));

            if (s.KernelNonpaged > 1536UL * 1048576UL)
                a.Add(new Advice(1, "Kernel nonpaged pool " + Fmt.Bytes(s.KernelNonpaged) + " is high (normally < 500 MB), usually caused by a leaking driver; cleaning tools cannot reclaim it. Use PoolMon to find the driver by its pool tag."));
            if (s.KernelPaged > 3UL * 1073741824UL)
                a.Add(new Advice(1, "Kernel paged pool " + Fmt.Bytes(s.KernelPaged) + " is large; a driver or system component may be leaking."));

            if (s.Modified > 3UL * 1073741824UL)
                a.Add(new Advice(0, "The modified page list holds " + Fmt.Bytes(s.Modified) + ", waiting to be written back to disk; once written it becomes available memory automatically."));

            if (rows != null)
            {
                List<ProcRow> leaks = new List<ProcRow>();
                foreach (ProcRow r in rows) if (r.Leak && !Protect.IsCritical(r.Name)) leaks.Add(r);
                leaks.Sort(delegate(ProcRow x, ProcRow y) { return y.LeakSlope.CompareTo(x.LeakSlope); });
                for (int i = 0; i < Math.Min(3, leaks.Count); i++)
                    a.Add(new Advice(1, "Suspected memory leak: " + leaks[i].Name + " (PID " + leaks[i].Pid + ") has private memory growing steadily at about " + leaks[i].LeakSlope.ToString("0.0")
                        + " MB/min, now " + Fmt.Bytes(leaks[i].Commit) + ". You can demote it on the Processes page, or restart the program."));
                // Who grew in the last 60 s (growth attribution)
                List<ProcRow> gr = new List<ProcRow>();
                foreach (ProcRow r in rows) if (r.Delta60 >= 256L * 1048576L && r.Name != "Memory Compression") gr.Add(r);
                gr.Sort(delegate(ProcRow x, ProcRow y) { return y.Delta60.CompareTo(x.Delta60); });
                if (gr.Count > 0)
                {
                    StringBuilder gs = new StringBuilder();
                    for (int i = 0; i < Math.Min(3, gr.Count); i++) { if (i > 0) gs.Append(", "); gs.Append(gr[i].Name).Append(" ").Append(Fmt.Signed(gr[i].Delta60)); }
                    a.Add(new Advice(gr[0].Delta60 >= 2L * 1073741824L ? 1 : 0, "Largest private commit growth in the last 60 s: " + gs + ". "));
                }

                // Handles: leak (steady growth) or far more than normal
                List<ProcRow> hh = new List<ProcRow>();
                foreach (ProcRow r in rows) if ((r.HandleLeak || r.HandleHog) && !Protect.IsCritical(r.Name)) hh.Add(r);
                hh.Sort(delegate(ProcRow x, ProcRow y) { return y.Handles.CompareTo(x.Handles); });
                for (int i = 0; i < Math.Min(3, hh.Count); i++)
                {
                    ProcRow r = hh[i];
                    double share = s.Handles > 0 ? 100.0 * r.Handles / s.Handles : 0;
                    a.Add(new Advice(1, (r.HandleLeak ? "Handle leak: " : "Too many handles: ") + r.Name + " (PID " + r.Pid + ") holds " + Wan(r.Handles) + " handles"
                        + (share >= 5 ? " (share of system total: " + share.ToString("0") + "%)" : "")
                        + (r.HandleLeak ? ", growing at about " + r.HandleSlope.ToString("0") + " per minute" : ", far above normal (usually < 10,000)")
                        + ". Handles are backed by kernel objects; holding huge numbers of them ties up kernel pool. Restarting the program/service usually resets the count, which also confirms whether it is the culprit."));
                }

                // Background process pegging a core
                double thr = Config.Cur.RunawayMin * 60.0;
                int fgPid = Sampler.I.Fg.Pid, shown = 0;
                foreach (ProcRow r in rows)
                {
                    if (shown >= 2) break;
                    if (r.BusySecs < thr || r.Pid == fgPid || r.IsGame || Protect.IsCritical(r.Name)) continue;
                    a.Add(new Advice(0, "Runaway background process: " + r.Name + " (PID " + r.Pid + ") has run flat out for about " + Watch.Dur(r.BusySecs) + ", using about "
                        + (r.CpuPct * Sys.Cores / 100.0).ToString("0.0") + " cores. If this is a batch job you expected, ignore it; otherwise you can demote or end it on the Processes page."));
                    shown++;
                }

                string big = TopBy(rows, false, 4);
                if (big.Length > 0) a.Add(new Advice(0, "Biggest processes (working set): " + big));
            }

            if (!s.CountersOk) a.Add(new Advice(1, "Performance counters unavailable; standby list / modified page data is missing. Run lodctr /r from an administrator command prompt to fix it."));
            if (!Sys.IsAdmin) a.Add(new Advice(0, "Restricted mode: system-wide cleaning (standby / modified page lists) and adjusting system service processes are unavailable. Click '● Restricted mode · click to elevate' at the top right to unlock all features."));

            a.Sort(delegate(Advice x, Advice y) { return y.Level.CompareTo(x.Level); });
            return a;
        }

        static string Wan(long n) { return n >= 1000000 ? (n / 1000000.0).ToString("0.00") + " M" : n.ToString("N0"); }

        internal static string Mins(double m)
        {
            if (m < 1) return "less than 1 min";
            if (m < 120) return ((int)m) + " min";
            return (m / 60.0).ToString("0.0") + " h";
        }

        internal static string TopBy(List<ProcRow> rows, bool byCommit, int n)
        {
            if (rows == null) return "";
            List<ProcRow> l = new List<ProcRow>();
            foreach (ProcRow r in rows) if (r.Name != "Memory Compression") l.Add(r);
            if (byCommit) l.Sort(delegate(ProcRow x, ProcRow y) { return y.Commit.CompareTo(x.Commit); });
            else l.Sort(delegate(ProcRow x, ProcRow y) { return y.WS.CompareTo(x.WS); });
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Math.Min(n, l.Count); i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(l[i].Name).Append(" ").Append(Fmt.Bytes(byCommit ? l[i].Commit : l[i].WS));
            }
            return sb.ToString();
        }
    }
}
