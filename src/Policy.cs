using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace Promus
{
    // 自动策略:条件 + 持续时间 + 冷却 + 游戏守护。默认关闭。
    // 关键原则:清理只能缓解"物理内存不足";提交量(虚拟内存承诺)过高清理无效,只告警不动手。
    internal static class Auto
    {
        public static volatile string Status = "未启用";
        public static event Action<CleanReport> Cleaned;
        public static event Action<string> Alert;

        static double lowSince = -1, lastRun = -1e9, commitSince = -1, lastAlert = -1e9, lastSkipLog = -1e9;

        public static double CooldownLeft(double now) { return Math.Max(0, lastRun + Config.Cur.AutoCooldownSec - now); }

        public static void Tick(MemSnap s, FgInfo fg, List<ProcRow> rows, double now)
        {
            Config c = Config.Cur;
            if (!c.AutoEnabled) { Status = "未启用"; lowSince = -1; commitSince = -1; return; }

            // 提交量过高:只告警(清理缓存无法降低提交量)。用校准后的等级:页面文件能自动扩容且没怎么用时不算风险
            if (s.CommitPct > c.AutoCommitPct && s.CommitLevel >= 2)
            {
                if (commitSince < 0) commitSince = now;
                if (now - commitSince >= c.AutoHoldSec && now - lastAlert >= c.AutoCooldownSec)
                {
                    lastAlert = now;
                    string top = "";
                    List<ProcRow> sorted = new List<ProcRow>(rows);
                    sorted.Sort(delegate(ProcRow a, ProcRow b) { return b.Commit.CompareTo(a.Commit); });
                    for (int i = 0; i < Math.Min(3, sorted.Count); i++) top += (i > 0 ? "、" : "") + sorted[i].Name + " " + Fmt.Bytes(sorted[i].Commit);
                    string eta = s.CommitEtaMin >= 0 && s.CommitEtaMin < 180 ? "(按当前增速约 " + Math.Max(1, (int)s.CommitEtaMin) + " 分钟到顶)" : "";
                    string msg = "提交量已达上限的 " + s.CommitPct.ToString("0") + "%" + eta + ",清理缓存无法缓解。提交最多:" + top + "。建议关闭其中不用的,或增大页面文件。";
                    Log.Warn(msg);
                    if (Alert != null) Alert(msg);
                }
            }
            else commitSince = -1;

            bool low = s.AvailPct < c.AutoAvailPct;
            if (!low) { lowSince = -1; Status = "监视中:可用内存 " + s.AvailPct.ToString("0") + "% ≥ 触发线 " + c.AutoAvailPct + "%"; return; }
            if (lowSince < 0) lowSince = now;      // 冷却期内也继续累计,冷却一结束若仍然偏低即可立刻响应
            double cool = CooldownLeft(now);
            if (cool > 0) { Status = "冷却中,还剩 " + (int)cool + " 秒(可用内存仍低于触发线)"; return; }
            double held = now - lowSince;
            if (held < c.AutoHoldSec) { Status = "可用内存偏低,已持续 " + (int)held + "/" + c.AutoHoldSec + " 秒"; return; }
            if (Cleaner.Busy) return;

            bool gaming = fg.Gaming;
            int prof = c.AutoProfile;
            if (gaming && c.GameGuard)
            {
                if (s.Level < 3)
                {
                    Status = "游戏守护:前台是全屏/游戏,已避让";
                    if (now - lastSkipLog > 300) { lastSkipLog = now; Log.Info("游戏守护:可用内存偏低但前台为全屏/游戏程序,本次不自动清理"); }
                    return;
                }
                prof = 0;   // 危急时也只做最温和的后台修剪
            }
            lastRun = now; lowSince = -1;
            Status = "正在自动清理(" + Cleaner.ProfileName(prof) + ")…";
            int pf = prof; bool g = gaming;
            Thread t = new Thread(delegate()
            {
                CleanReport r = Cleaner.Run(Cleaner.Profile(pf), "自动/" + Cleaner.ProfileName(pf), g, true);
                if (r != null && Cleaned != null) Cleaned(r);
            });
            t.IsBackground = true; t.Name = "Promus.AutoClean"; t.Start();
        }
    }

    // 进程规则引擎:新进程出现时套用一次;"超限修剪"按间隔限速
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
                // 只管当前登录会话里的进程,不碰系统服务(会话 0)和别的用户的进程。规则存在普通权限可写的 Promus.ini 里,
                // 而 Promus 常以管理员 + SeDebugPrivilege 运行:不加这一条,能改那个文件的程序就能借 Promus 去压低服务 / 安全软件
                if (r.Session != Sys.SessionId) continue;
                long ct;
                if (!applied.TryGetValue(r.Pid, out ct) || ct != r.CreateTime)
                {
                    applied[r.Pid] = r.CreateTime;
                    string msg = ProcCtl.ApplyRule(r, rule);
                    if (msg != null) Log.Info("规则 " + r.Name + " #" + r.Pid + ":" + msg);
                }
                if (rule.TrimOverMB > 0 && !r.Protected && !r.UiSensitive && !r.IsGame && r.Pid != fgPid
                    && r.WS > (ulong)rule.TrimOverMB * 1048576UL && r.IdleSecs >= 20)
                {
                    double lt;
                    if (!lastTrim.TryGetValue(r.Pid, out lt) || now - lt >= 120)
                    {
                        lastTrim[r.Pid] = now;
                        long f = ProcCtl.Trim(r.Pid);
                        if (f > 0) Log.Info("规则修剪 " + r.Name + " #" + r.Pid + ":工作集 " + Fmt.Bytes(r.WS) + ",释放约 " + Fmt.Bytes((ulong)f));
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

    // 跑飞进程提醒:后台进程连续占满核心超过阈值时提醒一次(只提醒,不动手)
    internal static class Watch
    {
        public static event Action<string> Runaway;
        public static double ThresholdSecs = -1;   // 自检用:覆盖配置里的分钟数

        public static string Dur(double secs) { return secs >= 120 ? (secs / 60.0).ToString("0") + " 分钟" : secs.ToString("0") + " 秒"; }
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
                string msg = "后台进程 " + r.Name + "(PID " + r.Pid + ")已连续约 " + Dur(r.BusySecs) + "占满约 "
                    + (r.CpuPct * Sys.Cores / 100.0).ToString("0.0") + " 个核心。如果这不是你预期的任务,可在「进程」页降级或结束它。";
                Log.Warn(msg);
                if (Runaway != null) Runaway(msg);
            }
            if (now - lastPrune > 300) { lastPrune = now; if (alerted.Count > 500) alerted.Clear(); }
        }
    }

    internal sealed class Advice
    {
        public int Level;      // 0 信息/良好 1 注意 2 严重
        public string Text;
        public Advice(int l, string t) { Level = l; Text = t; }
    }

    // "电脑专家"的文字诊断:基于当前数据解释现象,并说明该不该清理
    internal static class Advisor
    {
        public static List<Advice> Build(MemSnap s, List<ProcRow> rows)
        {
            List<Advice> a = new List<Advice>();
            if (s == null) return a;
            string avail = Fmt.Bytes(s.Avail) + "(" + s.AvailPct.ToString("0") + "%)";

            switch (s.Level)
            {
                case 0:
                    a.Add(new Advice(0, "内存余量充裕:可用 " + avail + "。现在不需要清理。备用列表里的 " + Fmt.Bytes(s.Standby)
                        + " 是 Windows 帮你缓存的程序和文件,再次用到时比读磁盘快得多;清掉它们只会让接下来的操作变慢。"));
                    break;
                case 1:
                    a.Add(new Advice(0, "内存余量正常:可用 " + avail + "。系统会自行回收缓存,无需手动干预。"));
                    break;
                case 2:
                    a.Add(new Advice(1, "内存偏紧:可用 " + avail + "。建议执行「智能清理」,并关闭不用的大户(见下方「占用最大」)。"));
                    break;
                default:
                    a.Add(new Advice(2, "内存危急:可用仅 " + avail + "。请立即执行智能清理;若仍无改善,结束占用最大的进程(「进程」页)。"));
                    break;
            }

            if (s.CountersOk && s.Level <= 1 && s.Free < 512UL * 1048576UL && s.Standby > 2UL * 1073741824UL)
                a.Add(new Advice(0, "「空闲」只有 " + Fmt.Bytes(s.Free) + " 是正常的:Windows 把闲置内存当缓存用了(备用 " + Fmt.Bytes(s.Standby)
                    + ")。判断内存够不够要看「可用」,而不是「空闲」。"));

            // ---- 提交量:先看校准后的风险,再解释原因 ----
            double cp = s.CommitPct;
            string commitTop = TopBy(rows, true, 3);
            string etaText = s.CommitEtaMin >= 0 && s.CommitEtaMin < 180
                ? "近 3 分钟提交量以约 +" + s.CommitSlopeGBMin.ToString("0.0") + " GB/分增长,按此约 " + Mins(s.CommitEtaMin) + "后触及现有提交上限" : "";
            string commitNums = cp.ToString("0") + "%(" + Fmt.Bytes(s.CommitTotal) + " / " + Fmt.Bytes(s.CommitLimit) + ")";
            if (s.CommitLevel >= 2)
            {
                a.Add(new Advice(s.CommitLevel >= 3 ? 2 : 1, "提交量已达上限的 " + commitNums + (etaText.Length > 0 ? "," + etaText : "")
                    + "。即使物理内存有余,提交耗尽也会让程序报「内存不足」。清理缓存降不下提交量,只能关掉提交大户(" + commitTop + ")或增大页面文件。"));
            }
            else if (cp >= 80)
            {
                a.Add(new Advice(0, "提交量 " + commitNums + ",但目前不构成风险:页面文件由系统管理,可自动扩容约 " + Fmt.Bytes(s.ExpandBytes) + "(磁盘剩余 " + Fmt.Bytes(s.DiskFree)
                    + "),实际只用了 " + s.PagefileUsedPct.ToString("0") + "%(约 " + Fmt.Bytes((ulong)(s.PagefileAlloc * s.PagefileUsedPct / 100.0)) + ")。"
                    + (etaText.Length > 0 ? etaText + "(到那之前系统会先扩容)。" : "") + "提交大户:" + commitTop + "。"));
            }
            else if (etaText.Length > 0 && s.CommitEtaMin < 90)
                a.Add(new Advice(1, etaText + "。"));

            if (s.VramTotal > 0 && s.VramUsed > 0 && (double)s.VramUsed / s.VramTotal >= 0.9)
            {
                string vt = Gpu.TopText(Sampler.I.GpuTop(3), 3, false);
                a.Add(new Advice(1, "显存已用 " + Fmt.Bytes(s.VramUsed) + " / " + Fmt.Bytes(s.VramTotal) + "(" + (100.0 * s.VramUsed / s.VramTotal).ToString("0")
                    + "%)" + (vt.Length > 0 ? ",占用最大:" + vt : "") + "。显存吃满时游戏会被迫把数据放进系统内存,可能掉帧。"));
            }

            if (s.HardFaultAvg >= 300 && s.AvailPct < 30)
                a.Add(new Advice(1, "近期硬错误约 " + s.HardFaultAvg.ToString("0") + " 页/秒,同时可用内存不高:系统正在频繁从磁盘换入数据,这才是真正会卡的内存压力。"));

            if (s.KernelNonpaged > 1536UL * 1048576UL)
                a.Add(new Advice(1, "内核非分页池 " + Fmt.Bytes(s.KernelNonpaged) + " 偏高(正常通常 < 500 MB),多由驱动程序泄漏造成,清理工具无法回收。可用 PoolMon 按池标签定位是哪个驱动。"));
            if (s.KernelPaged > 3UL * 1073741824UL)
                a.Add(new Advice(1, "内核分页池 " + Fmt.Bytes(s.KernelPaged) + " 偏大,疑似驱动或系统组件泄漏。"));

            if (s.Modified > 3UL * 1073741824UL)
                a.Add(new Advice(0, "修改页列表 " + Fmt.Bytes(s.Modified) + " 较多,它们在等待写回磁盘;写完会自动转为可用内存。"));

            if (rows != null)
            {
                List<ProcRow> leaks = new List<ProcRow>();
                foreach (ProcRow r in rows) if (r.Leak && !Protect.IsCritical(r.Name)) leaks.Add(r);
                leaks.Sort(delegate(ProcRow x, ProcRow y) { return y.LeakSlope.CompareTo(x.LeakSlope); });
                for (int i = 0; i < Math.Min(3, leaks.Count); i++)
                    a.Add(new Advice(1, "疑似内存泄漏:" + leaks[i].Name + "(PID " + leaks[i].Pid + ")私有内存以约 " + leaks[i].LeakSlope.ToString("0.0")
                        + " MB/分钟持续增长,当前 " + Fmt.Bytes(leaks[i].Commit) + "。可在「进程」页降级它,或重启该程序。"));
                // 过去 60 秒谁在涨(增长归因)
                List<ProcRow> gr = new List<ProcRow>();
                foreach (ProcRow r in rows) if (r.Delta60 >= 256L * 1048576L && r.Name != "Memory Compression") gr.Add(r);
                gr.Sort(delegate(ProcRow x, ProcRow y) { return y.Delta60.CompareTo(x.Delta60); });
                if (gr.Count > 0)
                {
                    StringBuilder gs = new StringBuilder();
                    for (int i = 0; i < Math.Min(3, gr.Count); i++) { if (i > 0) gs.Append("、"); gs.Append(gr[i].Name).Append(" ").Append(Fmt.Signed(gr[i].Delta60)); }
                    a.Add(new Advice(gr[0].Delta60 >= 2L * 1073741824L ? 1 : 0, "过去 60 秒私有提交涨得最多:" + gs + "。"));
                }

                // 句柄:泄漏(持续增长)或数量远超正常
                List<ProcRow> hh = new List<ProcRow>();
                foreach (ProcRow r in rows) if ((r.HandleLeak || r.HandleHog) && !Protect.IsCritical(r.Name)) hh.Add(r);
                hh.Sort(delegate(ProcRow x, ProcRow y) { return y.Handles.CompareTo(x.Handles); });
                for (int i = 0; i < Math.Min(3, hh.Count); i++)
                {
                    ProcRow r = hh[i];
                    double share = s.Handles > 0 ? 100.0 * r.Handles / s.Handles : 0;
                    a.Add(new Advice(1, (r.HandleLeak ? "句柄泄漏:" : "句柄过多:") + r.Name + "(PID " + r.Pid + ")持有 " + Wan(r.Handles) + " 个句柄"
                        + (share >= 5 ? "(占全机 " + share.ToString("0") + "%)" : "")
                        + (r.HandleLeak ? ",并以约 " + r.HandleSlope.ToString("0") + " 个/分钟增长" : ",远超正常水平(通常 < 1 万)")
                        + "。句柄背后是内核对象,大量不释放会占用内核池;重启该程序/服务通常能清零,可借此验证它是不是元凶。"));
                }

                // 后台持续满核
                double thr = Config.Cur.RunawayMin * 60.0;
                int fgPid = Sampler.I.Fg.Pid, shown = 0;
                foreach (ProcRow r in rows)
                {
                    if (shown >= 2) break;
                    if (r.BusySecs < thr || r.Pid == fgPid || r.IsGame || Protect.IsCritical(r.Name)) continue;
                    a.Add(new Advice(0, "后台持续满核:" + r.Name + "(PID " + r.Pid + ")已连续约 " + Watch.Dur(r.BusySecs) + "占满约 "
                        + (r.CpuPct * Sys.Cores / 100.0).ToString("0.0") + " 个核心。如果是你预期的批处理可以忽略;否则可在「进程」页降级或结束它。"));
                    shown++;
                }

                string big = TopBy(rows, false, 4);
                if (big.Length > 0) a.Add(new Advice(0, "占用最大(工作集):" + big));
            }

            if (!s.CountersOk) a.Add(new Advice(1, "性能计数器不可用,备用列表/修改页数据缺失。可在管理员命令行运行 lodctr /r 修复。"));
            if (!Sys.IsAdmin) a.Add(new Advice(0, "当前是受限模式:无法执行系统级清理(备用/修改页列表)和调整系统服务进程。点击右上角「● 受限模式 · 点击提权」解锁全部功能。"));

            a.Sort(delegate(Advice x, Advice y) { return y.Level.CompareTo(x.Level); });
            return a;
        }

        static string Wan(long n) { return n >= 10000 ? (n / 10000.0).ToString("0.0") + " 万" : n.ToString("N0"); }

        internal static string Mins(double m)
        {
            if (m < 1) return "不到 1 分钟";
            if (m < 120) return ((int)m) + " 分钟";
            return (m / 60.0).ToString("0.0") + " 小时";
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
                if (i > 0) sb.Append("、");
                sb.Append(l[i].Name).Append(" ").Append(Fmt.Bytes(byCommit ? l[i].Commit : l[i].WS));
            }
            return sb.ToString();
        }
    }
}
