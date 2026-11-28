using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Promus
{
    // Cleanup operations, ordered "cheapest first"; they always run in this order: trim first → then write back → finally drop caches
    internal enum CleanOp
    {
        TrimBackground = 0,   // Trim the working sets of idle background processes
        StandbyLow = 1,       // Purge the low-priority standby list
        FileCache = 2,        // Purge the system file cache working set
        ModifiedList = 3,     // Write back the modified page list
        StandbyAll = 4,       // Purge the entire standby list
        EmptyAll = 5          // Empty the working sets of all processes (system-wide, foreground included)
    }

    internal sealed class OpResult
    {
        public CleanOp Op; public bool Ok, Skipped; public string Msg = ""; public int Ms;
    }

    internal sealed class CleanReport
    {
        public DateTime Time; public string Source = ""; public int TotalMs;
        public MemSnap Before, After;
        public List<OpResult> Ops = new List<OpResult>();
        public long AvailDelta { get { return (long)After.Avail - (long)Before.Avail; } }
    }

    internal static class Cleaner
    {
        static int busy;
        public static bool Busy { get { return Thread.VolatileRead(ref busy) != 0; } }
        public static volatile CleanReport Last;

        public static string OpName(CleanOp op)
        {
            switch (op)
            {
                case CleanOp.TrimBackground: return "Trim idle background processes";
                case CleanOp.StandbyLow: return "Clear low-priority standby list";
                case CleanOp.FileCache: return "Clear system file cache";
                case CleanOp.ModifiedList: return "Write back modified page list";
                case CleanOp.StandbyAll: return "Clear entire standby list";
                default: return "Empty all process working sets";
            }
        }

        public static string OpDesc(CleanOp op)
        {
            switch (op)
            {
                case CleanOp.TrimBackground: return "Returns rarely used pages of big idle processes to the system (not foreground, game or protected ones). They stay on the standby list; reusing them is a cheap soft fault.";
                case CleanOp.StandbyLow: return "Drops only the lowest-priority cache pages (prefetched data that will probably never be used). Almost no side effects.";
                case CleanOp.FileCache: return "Shrinks the working set of the system file cache; its pages move to the standby list. Needs administrator rights.";
                case CleanOp.ModifiedList: return "Writes changed pages that are not on disk yet back to disk so they can be reclaimed. Causes a burst of disk writes.";
                case CleanOp.StandbyAll: return "Drops all cache pages. The memory numbers look better, but files and programs must be read from disk again, so things are slower for a while.";
                default: return "Forces a trim of every process on the system, including the programs you are using. They then fault their pages back in all at once, which can freeze things for a second or two.";
            }
        }

        public static string OpRisk(CleanOp op)
        {
            switch (op)
            {
                case CleanOp.TrimBackground: return "Low";
                case CleanOp.StandbyLow: return "Low";
                case CleanOp.FileCache: return "Low+";
                case CleanOp.ModifiedList: return "Med";
                case CleanOp.StandbyAll: return "Med+";
                default: return "High";
            }
        }

        // Profiles: 0 Gentle 1 Standard 2 Deep
        public static List<CleanOp> Profile(int p)
        {
            List<CleanOp> l = new List<CleanOp>();
            l.Add(CleanOp.TrimBackground); l.Add(CleanOp.StandbyLow);
            if (p >= 1) { l.Add(CleanOp.FileCache); l.Add(CleanOp.ModifiedList); }
            if (p >= 2) { l.Add(CleanOp.StandbyAll); }
            return l;
        }

        public static string ProfileName(int p) { return p == 0 ? "Gentle" : (p == 1 ? "Standard" : "Deep"); }

        // Smart clean: picks a profile by physical memory pressure. When memory is plentiful, trimming only causes disk writes with no benefit, so it does not trim.
        public static List<CleanOp> SmartPlan(MemSnap s, out string note)
        {
            if (s.Level == 0)
            {
                note = "Memory is plentiful: only the side-effect-free low-priority cache cleanup (no process trimming)";
                List<CleanOp> l = new List<CleanOp>(); l.Add(CleanOp.StandbyLow); return l;
            }
            int p = s.Level == 1 ? 0 : (s.Level == 2 ? 1 : 2);
            note = "Pressure: " + s.LevelText + "; using the '" + ProfileName(p) + "' profile";
            return Profile(p);
        }

        static int Order(CleanOp op)
        {
            switch (op)
            {
                case CleanOp.TrimBackground: return 0;
                case CleanOp.EmptyAll: return 1;
                case CleanOp.FileCache: return 2;
                case CleanOp.ModifiedList: return 3;
                case CleanOp.StandbyLow: return 4;
                default: return 5;
            }
        }

        // Synchronous (callers should call it on a worker thread). Only one cleanup at a time.
        public static CleanReport Run(IList<CleanOp> ops, string source, bool gaming, bool strictIdle)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return null;
            IntPtr th = Native.GetCurrentThread();
            Native.SetThreadPriority(th, 0x00010000);   // THREAD_MODE_BACKGROUND_BEGIN: lower this thread's CPU/IO/memory priority
            CleanReport rep = new CleanReport();
            try
            {
                rep.Time = DateTime.Now; rep.Source = source;
                rep.Before = Sampler.I.Capture();
                Stopwatch total = Stopwatch.StartNew();
                List<CleanOp> ordered = ops.Distinct().OrderBy(delegate(CleanOp o) { return Order(o); }).ToList();
                foreach (CleanOp op in ordered)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    OpResult r;
                    try { r = Exec(op, gaming, strictIdle); }
                    catch (Exception ex) { r = new OpResult(); r.Op = op; r.Ok = false; r.Msg = "Exception: " + ex.Message; }
                    r.Ms = (int)sw.ElapsedMilliseconds;
                    rep.Ops.Add(r);
                    Thread.Sleep(60);
                }
                Thread.Sleep(700);     // Wait for the memory lists and counters to settle before taking the "after cleanup" snapshot
                rep.After = Sampler.I.Capture();
                rep.TotalMs = (int)total.ElapsedMilliseconds;
            }
            finally
            {
                Native.SetThreadPriority(th, 0x00020000); // BACKGROUND_END
                Interlocked.Exchange(ref busy, 0);
            }
            Last = rep;
            Log.Info("Cleanup done [" + source + "] in " + rep.TotalMs + "ms, available memory " + Fmt.Bytes(rep.Before.Avail) + " → " + Fmt.Bytes(rep.After.Avail)
                + " (" + Fmt.Signed(rep.AvailDelta) + "); " + Summary(rep));
            return rep;
        }

        public static string Summary(CleanReport rep)
        {
            StringBuilder sb = new StringBuilder();
            foreach (OpResult r in rep.Ops)
            {
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(OpName(r.Op)).Append(r.Ok ? " ✓" : (r.Skipped ? " (skipped)" : " ✗")).Append(" ").Append(r.Msg);
            }
            return sb.ToString();
        }

        static OpResult Res(CleanOp op, bool ok, string msg) { OpResult r = new OpResult(); r.Op = op; r.Ok = ok; r.Msg = msg; return r; }
        static OpResult Skip(CleanOp op, string msg) { OpResult r = Res(op, false, msg); r.Skipped = true; return r; }

        static OpResult Exec(CleanOp op, bool gaming, bool strictIdle)
        {
            switch (op)
            {
                case CleanOp.TrimBackground: return TrimBackground(strictIdle);
                case CleanOp.StandbyLow: return MemList(op, 5);
                case CleanOp.ModifiedList: return MemList(op, 3);
                case CleanOp.StandbyAll: return MemList(op, 4);
                case CleanOp.EmptyAll:
                    if (gaming) return Skip(op, "Full-screen app/game detected; skipped (it would make the game fault its pages back in all at once)");
                    return MemList(op, 2);
                default: return FileCache();
            }
        }

        static OpResult MemList(CleanOp op, int cmd)
        {
            if (Demo.On) { Demo.CleanMemList(cmd); return Res(op, true, "Done"); }       // Demo mode: only change the fake model, never call the system APIs
            if (!Sys.PrivProfile) return Skip(op, "Needs administrator rights");
            IntPtr p = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(p, cmd);
                int st = Native.NtSetSystemInformation(80, p, 4);   // SystemMemoryListInformation
                return st == 0 ? Res(op, true, "Done") : Res(op, false, "NTSTATUS 0x" + st.ToString("X8"));
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        static OpResult FileCache()
        {
            CleanOp op = CleanOp.FileCache;
            if (Demo.On) { Demo.CleanFileCache(); return Res(op, true, "Done"); }
            if (!Sys.PrivQuota) return Skip(op, "Needs administrator rights");
            if (Native.SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0)) return Res(op, true, "Done");
            // Fallback: SystemFileCacheInformation (21), set the min/max working set to -1
            IntPtr p = Marshal.AllocHGlobal(64);
            try
            {
                for (int i = 0; i < 64; i += 8) Marshal.WriteInt64(p, i, 0);
                Marshal.WriteInt64(p, 24, -1); Marshal.WriteInt64(p, 32, -1);
                int st = Native.NtSetSystemInformation(21, p, 64);
                return st == 0 ? Res(op, true, "Done (fallback API)") : Res(op, false, "NTSTATUS 0x" + st.ToString("X8"));
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        // Candidates: not protected, not UI-sensitive, not foreground, not on the game list, working set big enough, and really idle lately
        public static List<ProcRow> TrimCandidates(bool strictIdle)
        {
            List<ProcRow> rows = Sampler.I.Procs;
            int fgPid; bool fgFull;
            FgProbe.Query(out fgPid, out fgFull);      // Query now; don't use a cache that may lag behind
            Config c = Config.Cur;
            ulong min = (ulong)c.TrimMinMB * 1048576UL;
            double cpuMax = strictIdle ? 1.0 : 5.0;
            double idleMin = strictIdle ? 30 : 0;
            List<ProcRow> res = new List<ProcRow>();
            foreach (ProcRow r in rows)
            {
                if (r.Protected || r.UiSensitive || r.IsGame) continue;
                if (r.Pid == fgPid || r.Pid == Sys.SelfPid || r.Pid <= 4) continue;
                if (r.WS < min) continue;
                if (r.CpuPct > cpuMax || r.IdleSecs < idleMin) continue;
                res.Add(r);
            }
            res.Sort(delegate(ProcRow a, ProcRow b) { return b.WS.CompareTo(a.WS); });
            return res;
        }

        static OpResult TrimBackground(bool strictIdle)
        {
            CleanOp op = CleanOp.TrimBackground;
            List<ProcRow> cands = TrimCandidates(strictIdle);
            int ok = 0, fail = 0, skippedBudget = 0; long freed = 0;
            ulong budget = (ulong)Config.Cur.TrimBudgetMB * 1048576UL, planned = 0;
            foreach (ProcRow r in cands)
            {
                // Budget: trimmed private dirty pages have to be written to the page file, so too many at once means a burst of disk writes. Enforced strictly; raise the budget to trim more
                if (planned + r.WS > budget) { skippedBudget++; continue; }
                long f = ProcCtl.Trim(r.Pid);
                if (f >= 0) { ok++; freed += f; planned += r.WS; } else fail++;
                Thread.Sleep(15);      // Rate limit: avoid causing a sudden wave of page faults
            }
            if (cands.Count == 0) return Res(op, true, "No eligible background processes");
            return Res(op, true, "Trim " + ok + " processes, working sets down about " + Fmt.Bytes((ulong)Math.Max(0, freed))
                + (fail > 0 ? " (" + fail + " without access)" : "") + (skippedBudget > 0 ? " (budget of " + Config.Cur.TrimBudgetMB + "MB reached; " + skippedBudget + " more not processed)" : ""));
        }
    }
}
