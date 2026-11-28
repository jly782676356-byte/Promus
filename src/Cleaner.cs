using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Promus
{
    // 清理操作,按"代价从低到高"排列;执行顺序固定为:先修剪 → 再写回 → 最后丢弃缓存
    internal enum CleanOp
    {
        TrimBackground = 0,   // 修剪后台空闲进程工作集
        StandbyLow = 1,       // 清空低优先级备用列表
        FileCache = 2,        // 清空系统文件缓存工作集
        ModifiedList = 3,     // 写回修改页列表
        StandbyAll = 4,       // 清空全部备用列表
        EmptyAll = 5          // 清空所有进程工作集(系统级,含前台)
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
                case CleanOp.TrimBackground: return "修剪后台空闲进程";
                case CleanOp.StandbyLow: return "清空低优先级备用列表";
                case CleanOp.FileCache: return "清空系统文件缓存";
                case CleanOp.ModifiedList: return "写回修改页列表";
                case CleanOp.StandbyAll: return "清空全部备用列表";
                default: return "清空所有进程工作集";
            }
        }

        public static string OpDesc(CleanOp op)
        {
            switch (op)
            {
                case CleanOp.TrimBackground: return "把空闲的大进程不常用的页还给系统(不碰前台/游戏/受保护进程)。页仍留在备用列表,再用时是廉价的软缺页。";
                case CleanOp.StandbyLow: return "只丢弃优先级最低的缓存页(预读但很可能用不上的数据)。几乎无副作用。";
                case CleanOp.FileCache: return "收缩系统文件缓存占用的工作集,页转入备用列表。需要管理员权限。";
                case CleanOp.ModifiedList: return "把改过但还没落盘的页写回磁盘,使其可被回收。会产生一阵磁盘写入。";
                case CleanOp.StandbyAll: return "丢弃全部缓存页。内存数字变好看,但之后读文件/启动程序要重新读盘,短期内会变慢。";
                default: return "对系统里每一个进程强制修剪,包括正在使用的程序。随后它们会集中缺页换回,可能造成一两秒卡顿。";
            }
        }

        public static string OpRisk(CleanOp op)
        {
            switch (op)
            {
                case CleanOp.TrimBackground: return "低";
                case CleanOp.StandbyLow: return "低";
                case CleanOp.FileCache: return "中低";
                case CleanOp.ModifiedList: return "中";
                case CleanOp.StandbyAll: return "中高";
                default: return "高";
            }
        }

        // 方案:0 温和 1 标准 2 深度
        public static List<CleanOp> Profile(int p)
        {
            List<CleanOp> l = new List<CleanOp>();
            l.Add(CleanOp.TrimBackground); l.Add(CleanOp.StandbyLow);
            if (p >= 1) { l.Add(CleanOp.FileCache); l.Add(CleanOp.ModifiedList); }
            if (p >= 2) { l.Add(CleanOp.StandbyAll); }
            return l;
        }

        public static string ProfileName(int p) { return p == 0 ? "温和" : (p == 1 ? "标准" : "深度"); }

        // 智能清理:按物理内存压力选方案。内存充裕时修剪只会制造磁盘写入、没有收益,所以不修剪。
        public static List<CleanOp> SmartPlan(MemSnap s, out string note)
        {
            if (s.Level == 0)
            {
                note = "内存充裕,只做无副作用的低优先级缓存清理(不修剪进程)";
                List<CleanOp> l = new List<CleanOp>(); l.Add(CleanOp.StandbyLow); return l;
            }
            int p = s.Level == 1 ? 0 : (s.Level == 2 ? 1 : 2);
            note = "压力" + s.LevelText + ",采用「" + ProfileName(p) + "」方案";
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

        // 同步执行(调用方应在工作线程里调用)。同一时刻只允许一次清理。
        public static CleanReport Run(IList<CleanOp> ops, string source, bool gaming, bool strictIdle)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return null;
            IntPtr th = Native.GetCurrentThread();
            Native.SetThreadPriority(th, 0x00010000);   // THREAD_MODE_BACKGROUND_BEGIN:降低本线程的 CPU/IO/内存优先级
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
                    catch (Exception ex) { r = new OpResult(); r.Op = op; r.Ok = false; r.Msg = "异常: " + ex.Message; }
                    r.Ms = (int)sw.ElapsedMilliseconds;
                    rep.Ops.Add(r);
                    Thread.Sleep(60);
                }
                Thread.Sleep(700);     // 等内存列表与计数器稳定再取"清理后"快照
                rep.After = Sampler.I.Capture();
                rep.TotalMs = (int)total.ElapsedMilliseconds;
            }
            finally
            {
                Native.SetThreadPriority(th, 0x00020000); // BACKGROUND_END
                Interlocked.Exchange(ref busy, 0);
            }
            Last = rep;
            Log.Info("清理完成[" + source + "] 耗时 " + rep.TotalMs + "ms,可用内存 " + Fmt.Bytes(rep.Before.Avail) + " → " + Fmt.Bytes(rep.After.Avail)
                + "(" + Fmt.Signed(rep.AvailDelta) + ");" + Summary(rep));
            return rep;
        }

        public static string Summary(CleanReport rep)
        {
            StringBuilder sb = new StringBuilder();
            foreach (OpResult r in rep.Ops)
            {
                if (sb.Length > 0) sb.Append(";");
                sb.Append(OpName(r.Op)).Append(r.Ok ? "✓" : (r.Skipped ? "(跳过)" : "✗")).Append(" ").Append(r.Msg);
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
                    if (gaming) return Skip(op, "检测到全屏/游戏,已跳过(会让游戏集中缺页)");
                    return MemList(op, 2);
                default: return FileCache();
            }
        }

        static OpResult MemList(CleanOp op, int cmd)
        {
            if (Demo.On) { Demo.CleanMemList(cmd); return Res(op, true, "已完成"); }       // 演示模式:只改假模型,不调用系统接口
            if (!Sys.PrivProfile) return Skip(op, "需要管理员权限");
            IntPtr p = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(p, cmd);
                int st = Native.NtSetSystemInformation(80, p, 4);   // SystemMemoryListInformation
                return st == 0 ? Res(op, true, "已完成") : Res(op, false, "NTSTATUS 0x" + st.ToString("X8"));
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        static OpResult FileCache()
        {
            CleanOp op = CleanOp.FileCache;
            if (Demo.On) { Demo.CleanFileCache(); return Res(op, true, "已完成"); }
            if (!Sys.PrivQuota) return Skip(op, "需要管理员权限");
            if (Native.SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0)) return Res(op, true, "已完成");
            // 备用路径:SystemFileCacheInformation(21),Min/Max 工作集设为 -1
            IntPtr p = Marshal.AllocHGlobal(64);
            try
            {
                for (int i = 0; i < 64; i += 8) Marshal.WriteInt64(p, i, 0);
                Marshal.WriteInt64(p, 24, -1); Marshal.WriteInt64(p, 32, -1);
                int st = Native.NtSetSystemInformation(21, p, 64);
                return st == 0 ? Res(op, true, "已完成(备用接口)") : Res(op, false, "NTSTATUS 0x" + st.ToString("X8"));
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        // 候选:非受保护、非界面敏感、非前台、非游戏名单、工作集够大、且最近确实空闲
        public static List<ProcRow> TrimCandidates(bool strictIdle)
        {
            List<ProcRow> rows = Sampler.I.Procs;
            int fgPid; bool fgFull;
            FgProbe.Query(out fgPid, out fgFull);      // 现查,不用可能滞后的缓存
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
                // 预算:被修剪的私有脏页要写进页面文件,量太大就是一次磁盘写入突发。严格执行,想多修剪请调高预算
                if (planned + r.WS > budget) { skippedBudget++; continue; }
                long f = ProcCtl.Trim(r.Pid);
                if (f >= 0) { ok++; freed += f; planned += r.WS; } else fail++;
                Thread.Sleep(15);      // 限速:避免瞬时给系统制造一波缺页
            }
            if (cands.Count == 0) return Res(op, true, "没有符合条件的后台进程");
            return Res(op, true, "修剪 " + ok + " 个进程,工作集合计下降约 " + Fmt.Bytes((ulong)Math.Max(0, freed))
                + (fail > 0 ? "(" + fail + " 个无权限)" : "") + (skippedBudget > 0 ? "(受预算 " + Config.Cur.TrimBudgetMB + "MB 限制,另有 " + skippedBudget + " 个未处理)" : ""));
        }
    }
}
