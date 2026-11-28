using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Promus
{
    // 命令行自检:Promus.exe --selftest [输出文件] [--ops] [--deep]
    // 不弹窗,把结果写进文本文件,用来在没有人盯着界面时验证底层数据与控制能力
    internal static partial class SelfTest
    {
        static StringBuilder sb = new StringBuilder();
        static int fails;
        static bool leakE2E;
        static void P(string s) { sb.AppendLine(s); }
        static void Check(bool ok, string what)
        {
            if (!ok) fails++;
            P((ok ? "  [通过] " : "  [失败] ") + what);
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
            try { if (Demo.On) DemoBody(); else Body(ops, deep, trim); }      // 演示模式:只检查假数据(见 Demo.cs),不碰真实机器
            catch (Exception ex) { P("自检异常: " + ex); fails++; }
            PublicRelease();        // SelfTest3.cs
            P(""); P(fails == 0 ? "=== 全部通过 ===" : "=== 有 " + fails + " 项失败 ===");
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
            return fails == 0 ? 0 : 1;
        }

        static void Body(bool ops, bool deep, bool trim)
        {
            P("== 环境 ==");
            P("系统: " + Environment.OSVersion.VersionString + "  64位进程=" + Environment.Is64BitProcess + "  逻辑核心=" + Sys.Cores);
            P("管理员=" + Sys.IsAdmin + "  SeProfileSingleProcess=" + Sys.PrivProfile + "  SeIncreaseQuota=" + Sys.PrivQuota + "  SeDebug=" + Sys.PrivDebug);

            P(""); P("== 内存快照 ==");
            Sampler.I.InitCounters();
            Thread.Sleep(1100);
            MemSnap s = Sampler.I.Capture();
            P("性能计数器可用=" + s.CountersOk);
            P("总 " + Fmt.Bytes(s.Total) + "  可用 " + Fmt.Bytes(s.Avail) + " (" + s.AvailPct.ToString("0.0") + "%)  已用 " + s.UsedPct.ToString("0.0") + "%");
            P("进程使用 " + Fmt.Bytes(s.InUse) + "  修改页 " + Fmt.Bytes(s.Modified) + "  备用 " + Fmt.Bytes(s.Standby)
                + "(核心 " + Fmt.Bytes(s.StandbyCore) + " / 普通 " + Fmt.Bytes(s.StandbyNormal) + " / 保留 " + Fmt.Bytes(s.StandbyReserve) + ")  空闲 " + Fmt.Bytes(s.Free));
            P("提交 " + Fmt.Bytes(s.CommitTotal) + " / " + Fmt.Bytes(s.CommitLimit) + " (" + s.CommitPct.ToString("0.0") + "%)  峰值 " + Fmt.Bytes(s.CommitPeak));
            P("系统缓存 " + Fmt.Bytes(s.SystemCache) + "  内核分页池 " + Fmt.Bytes(s.KernelPaged) + "  非分页池 " + Fmt.Bytes(s.KernelNonpaged));
            P("句柄 " + s.Handles + "  进程 " + s.Processes + "  线程 " + s.Threads);
            P("换页: PagesInput " + s.PagesInput.ToString("0.0") + "/s  PageReads " + s.PageReads.ToString("0.0") + "/s  PageFaults " + s.PageFaults.ToString("0")+ "/s");
            P("压力: " + s.LevelText + " —— " + s.Reason);
            Check(s.Total > 0 && s.Avail > 0 && s.Avail <= s.Total, "物理内存总量/可用量合理");
            Check(s.CommitLimit >= s.Total, "提交上限 ≥ 物理内存");
            if (s.CountersOk)
            {
                ulong sum = s.InUse + s.Modified + s.Standby + s.Free;
                double diff = Math.Abs((double)sum - (double)s.Total) / s.Total;
                Check(diff < 0.01, "构成之和 = 总量(偏差 " + (diff * 100).ToString("0.00") + "%)");
                double availDiff = Math.Abs((double)(s.Standby + s.Free) - (double)s.Avail) / s.Total;
                Check(availDiff < 0.02, "备用+空闲 ≈ 可用(偏差 " + (availDiff * 100).ToString("0.00") + "% 总量)");
            }

            P(""); P("== 进程表解析(对照 System.Diagnostics.Process)==");
            Sampler.I.RefreshProcsNow();
            Thread.Sleep(2000);
            List<ProcRow> rows = Sampler.I.RefreshProcsNow();
            Check(rows != null && rows.Count > 20, "解析出进程数 " + (rows == null ? 0 : rows.Count));
            List<ProcRow> byWs = new List<ProcRow>(rows);
            byWs.Sort(delegate(ProcRow a, ProcRow b) { return b.WS.CompareTo(a.WS); });
            P("工作集 Top 8:");
            for (int i = 0; i < Math.Min(8, byWs.Count); i++)
            {
                ProcRow r = byWs[i];
                P("  " + r.Name.PadRight(26) + " PID " + r.Pid.ToString().PadLeft(6) + "  WS " + Fmt.Bytes(r.WS).PadLeft(9) + "  私有WS " + Fmt.Bytes(r.PrivWS).PadLeft(9)
                    + "  提交 " + Fmt.Bytes(r.Commit).PadLeft(9) + "  句柄 " + r.Handles + "  线程 " + r.Threads + "  CPU " + r.CpuPct.ToString("0.0") + "%");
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
                        else P("    对不上: " + r.Name + " PID " + r.Pid + " WS(" + Fmt.Bytes((ulong)ws) + " vs " + Fmt.Bytes(r.WS) + ") 提交(" + Fmt.Bytes((ulong)pm) + " vs " + Fmt.Bytes(r.Commit) + ") 线程(" + p.Threads.Count + " vs " + r.Threads + ") 名称(" + p.ProcessName + ")");
                    }
                }
                catch { }
            }
            Check(cmp >= 5 && good >= cmp - 1, "与 Process 类交叉验证 " + good + "/" + cmp + " 个进程的名称/工作集/提交/线程一致");
            ProcessTableSelfCheck(rows);

            P(""); P("== 前台窗口 ==");
            int fp; bool full; FgProbe.Query(out fp, out full);
            string fn = ""; foreach (ProcRow r in rows) if (r.Pid == fp) fn = r.Name;
            P("前台 PID " + fp + " (" + fn + ")  全屏=" + full);

            P(""); P("== 保护分级 ==");
            Check(Protect.IsCritical("lsass.exe") && Protect.IsCritical("System") && !Protect.IsCritical("chrome.exe"), "关键进程识别");
            Check(Protect.IsUiSensitive("explorer.exe"), "界面敏感进程识别");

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
            Check(self == 1, "进程表包含自身 PID " + Sys.SelfPid);
        }

        static void Ops(List<ProcRow> rows, bool deep, bool trim)
        {
            P(""); P("== 单进程控制(对一个临时子进程)==");
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping -n 60 127.0.0.1 > nul");
            psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process child = Process.Start(psi);
            Thread.Sleep(600);
            int pid = child.Id;
            string e;
            P("目标: cmd.exe PID " + pid);
            P("初始: 内存优先级=" + ProcCtl.GetMemPrio(pid) + " CPU优先级序号=" + ProcCtl.GetPriIndex(pid) + " 效率模式=" + ProcCtl.GetEco(pid));
            Check(ProcCtl.GetMemPrio(pid) == 5, "默认内存优先级为 5");

            Check(ProcCtl.SetMemPrio(pid, 2, out e) && ProcCtl.GetMemPrio(pid) == 2, "设置内存优先级=2 并读回" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetPriIndex(pid, 1, out e) && ProcCtl.GetPriIndex(pid) == 1, "设置 CPU 优先级=低于正常 并读回" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetEco(pid, 1, out e) && ProcCtl.GetEco(pid) == 1, "效率模式开启并读回" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetEco(pid, 2, out e) && ProcCtl.GetEco(pid) == 2, "效率模式关闭(强制全速)并读回" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetEco(pid, 0, out e) && ProcCtl.GetEco(pid) == 0, "效率模式恢复系统默认并读回" + (e.Length > 0 ? "(" + e + ")" : ""));

            ulong mn, mx; uint fl;
            Check(ProcCtl.SetWsMax(pid, 40UL << 20, false, out e) && ProcCtl.GetWsLimit(pid, out mn, out mx, out fl) && mx == (40UL << 20), "软上限 40MB 设置并读回" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.SetWsMax(pid, 60UL << 20, true, out e) && ProcCtl.GetWsLimit(pid, out mn, out mx, out fl) && (fl & 0x4) != 0, "硬上限 60MB 设置并读回标志位" + (e.Length > 0 ? "(" + e + ")" : ""));
            Check(ProcCtl.ClearWsLimit(pid, out e) && ProcCtl.GetWsLimit(pid, out mn, out mx, out fl) && (fl & 0x5) == 0, "取消上限后硬限制标志清除" + (e.Length > 0 ? "(" + e + ")" : ""));
            long freed = ProcCtl.Trim(pid);
            Check(freed >= 0, "修剪工作集(释放约 " + (freed < 0 ? 0 : freed / 1024) + " KB)");
            P("降级: " + ProcCtl.Demote(pid));
            P("恢复: " + ProcCtl.Restore(pid));
            Check(ProcCtl.GetMemPrio(pid) == 5 && ProcCtl.GetPriIndex(pid) == 2 && ProcCtl.GetEco(pid) == 0, "恢复默认后三项均回到默认");
            Check(ProcCtl.Kill(pid, out e), "结束进程");
            child.WaitForExit(2000);
            Check(child.HasExited, "进程确已退出");
            child.Dispose();

            P(""); P("== 保护拦截 ==");
            ProcRule rr = new ProcRule(); rr.Name = "lsass.exe"; rr.MemPrio = 1;
            ProcRow fake = new ProcRow(); fake.Pid = 99999; fake.Name = "lsass.exe";
            Check(ProcCtl.ApplyRule(fake, rr) == null, "对关键进程应用规则被拒绝");

            P(""); P("== 清理引擎 ==");
            List<ProcRow> cands = Cleaner.TrimCandidates(false);
            P("修剪候选 " + cands.Count + " 个(阈值 " + Config.Cur.TrimMinMB + "MB):");
            for (int i = 0; i < Math.Min(5, cands.Count); i++) P("  " + cands[i].Name + " PID " + cands[i].Pid + " WS " + Fmt.Bytes(cands[i].WS) + " CPU " + cands[i].CpuPct.ToString("0.0") + "%");
            Check(!cands.Exists(delegate(ProcRow r) { return r.Pid == Sys.SelfPid || r.Name == "explorer.exe" || r.Name == "dwm.exe"; }), "候选不含自身/explorer/dwm");
            int fp; bool fs; FgProbe.Query(out fp, out fs);
            Check(!cands.Exists(delegate(ProcRow r) { return r.Pid == fp; }), "候选不含当前前台进程");

            for (int w = 0; w < 100 && Cleaner.Busy; w++) Thread.Sleep(100);
            // 默认不真实修剪后台进程(会产生页面文件写入);加 --trim 才包含。--deep 追加系统级操作
            List<CleanOp> plan = new List<CleanOp>();
            plan.Add(CleanOp.StandbyLow);
            if (trim) plan.Add(CleanOp.TrimBackground);
            if (deep) { plan.Add(CleanOp.FileCache); plan.Add(CleanOp.ModifiedList); }
            P("本次执行的操作: " + string.Join("、", plan.ConvertAll<string>(delegate(CleanOp o) { return Cleaner.OpName(o); }).ToArray()));
            CleanReport rep = Cleaner.Run(plan, "自检", false, false);
            Check(rep != null, "清理执行完成");
            if (rep != null)
            {
                P("耗时 " + rep.TotalMs + "ms  可用 " + Fmt.Bytes(rep.Before.Avail) + " → " + Fmt.Bytes(rep.After.Avail) + " (" + Fmt.Signed(rep.AvailDelta) + ")");
                P("备用 " + Fmt.Bytes(rep.Before.Standby) + " → " + Fmt.Bytes(rep.After.Standby) + "  修改页 " + Fmt.Bytes(rep.Before.Modified) + " → " + Fmt.Bytes(rep.After.Modified));
                foreach (OpResult r in rep.Ops) P("  " + Cleaner.OpName(r.Op).PadRight(14) + (r.Ok ? " 成功 " : (r.Skipped ? " 跳过 " : " 失败 ")) + r.Ms + "ms  " + r.Msg);
                if (Sys.IsAdmin) foreach (OpResult r in rep.Ops) Check(r.Ok, "管理员下操作成功: " + Cleaner.OpName(r.Op));
            }
        }
    }
}
