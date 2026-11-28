using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;

namespace Promus
{
    // 逻辑层自检:配置读写、规则引擎、自动策略决策、智能方案、顾问文案、泄漏检测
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
            // 复制 ping.exe 成唯一名字,保证规则只会命中这个测试进程,不会碰到用户的任何真实进程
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
            P(""); P("== 逻辑层 ==");
            string savedDir = Config.Dir; Config nowCfg = Config.Cur;
            string tmpDir = Path.Combine(Path.GetTempPath(), "promus_selftest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            Config.Dir = tmpDir;
            try
            {
                // ---- 配置往返 ----
                Config c = new Config();
                c.AutoEnabled = true; c.AutoAvailPct = 12; c.AutoHoldSec = 7; c.TrimBudgetMB = 4096; c.GameGuard = false;
                c.ProtectText = "keep.exe,Other"; c.GamesText = "game.exe";
                ProcRule r = new ProcRule(); r.Name = "chrome.exe"; r.MemPrio = 3; r.PriClass = 2; r.WsMaxMB = 1500; r.WsHard = true; r.Eco = 1; r.TrimOverMB = 800;
                c.Rules.Add(r);
                Config.Cur = c; c.Save();
                Config.Load();
                Config l = Config.Cur;
                Check(l.AutoEnabled && l.AutoAvailPct == 12 && l.AutoHoldSec == 7 && l.TrimBudgetMB == 4096 && !l.GameGuard, "配置往返:自动策略参数");
                ProcRule lr = l.FindRule("CHROME.EXE");
                Check(lr != null && lr.MemPrio == 3 && lr.PriClass == 2 && lr.WsMaxMB == 1500 && lr.WsHard && lr.Eco == 1 && lr.TrimOverMB == 800, "配置往返:规则全部字段(含大小写不敏感查找)");
                Check(l.ProtectSet.Contains("keep.exe") && l.ProtectSet.Contains("other.exe") && l.GameSet.Contains("GAME.EXE"), "配置往返:名单(自动补 .exe、不分大小写)");
                File.WriteAllText(Config.FilePath, "samplems=50\nautoavailpct=999\nrule=bad\nrule=x.exe|9|9|-5|0|0|0\n", new System.Text.UTF8Encoding(true));
                Config.Load();
                Check(Config.Cur.SampleMs == 500 && Config.Cur.AutoAvailPct == 60, "配置:越界值被钳制到合法范围");

                // ---- 泄漏斜率算法 ----
                List<double> t = new List<double>(), v = new List<double>();
                for (int i = 0; i < 30; i++) { t.Add(i * 10); v.Add(100 + 5.0 * (i * 10 / 60.0)); }
                double r2; double sl = ProcessTable.Slope(t, v, 0, out r2);
                Check(Math.Abs(sl - 5.0) < 0.01 && r2 > 0.999, "斜率算法:匀速 5MB/分增长 → 斜率 " + sl.ToString("0.000") + " R²=" + r2.ToString("0.000"));
                v.Clear(); Random rnd = new Random(7);
                for (int i = 0; i < 30; i++) v.Add(500 + rnd.NextDouble() * 30);
                sl = ProcessTable.Slope(t, v, 0, out r2);
                Check(r2 < 0.5, "斜率算法:无趋势的抖动 R² 很低(" + r2.ToString("0.00") + "),不会被误判");
                v.Clear();
                for (int i = 0; i < 30; i++) v.Add(i < 15 ? 200 : 2200);   // 一次性阶跃(如游戏加载关卡)
                sl = ProcessTable.Slope(t, v, 0, out r2);
                Check(r2 < 0.8 || sl < 3, "斜率算法:一次性阶跃增长不满足\"持续线性增长\"(R²=" + r2.ToString("0.00") + ")");

                // ---- 智能方案 ----
                string note;
                List<CleanOp> p0 = Cleaner.SmartPlan(Snap(64, 40, 20, 0), out note);
                Check(p0.Count == 1 && p0[0] == CleanOp.StandbyLow, "智能方案:内存充裕 → 只做低优先级缓存清理,不修剪(" + note + ")");
                List<CleanOp> p2 = Cleaner.SmartPlan(Snap(64, 5, 20, 2), out note);
                Check(p2.Contains(CleanOp.TrimBackground) && p2.Contains(CleanOp.ModifiedList) && !p2.Contains(CleanOp.StandbyAll), "智能方案:紧张 → 标准方案(" + note + ")");
                List<CleanOp> p3 = Cleaner.SmartPlan(Snap(64, 1, 20, 3), out note);
                Check(p3.Contains(CleanOp.StandbyAll) && !p3.Contains(CleanOp.EmptyAll), "智能方案:危急 → 深度方案但绝不自动包含\"清空所有进程工作集\"");

                // ---- 游戏时跳过系统级全清 ----
                CleanReport gr = Cleaner.Run(new CleanOp[] { CleanOp.EmptyAll }, "自检", true, false);
                Check(gr != null && gr.Ops.Count == 1 && gr.Ops[0].Skipped && gr.Ops[0].Msg.Contains("游戏"), "游戏中:\"清空所有进程工作集\"被拦截(" + (gr == null ? "" : gr.Ops[0].Msg) + ")");

                // ---- 顾问文案 ----
                List<Advice> a0 = Advisor.Build(Snap(64, 40, 20, 0), rows);
                Check(a0.Count > 0 && a0.Exists(delegate(Advice x) { return x.Text.Contains("不需要清理"); }), "顾问:内存充裕时明确建议\"不需要清理\"");
                List<Advice> a3 = Advisor.Build(Snap(64, 1, 20, 3), rows);
                Check(a3[0].Level == 2 && a3[0].Text.Contains("危急"), "顾问:危急时排第一且为严重级别");
                List<Advice> ac = Advisor.Build(Snap(64, 40, 92, 0), rows);
                Check(ac.Exists(delegate(Advice x) { return x.Level == 2 && x.Text.Contains("提交量") && x.Text.Contains("降不下"); }), "顾问:提交量过高时说明清理无效");

                // ---- 规则引擎(对唯一命名的测试进程)----
                string probe; Process child = StartProbe(out probe);
                try
                {
                    Config.Cur = new Config(); Config.Cur.RulesEnabled = true;
                    ProcRule pr = new ProcRule(); pr.Name = "promus_test_probe.exe"; pr.MemPrio = 2; pr.PriClass = 1; pr.Eco = 1;
                    Config.Cur.Rules.Add(pr); Config.Cur.RebuildSets();
                    List<ProcRow> now = Sampler.I.RefreshProcsNow();
                    ProcRow found = now.Find(delegate(ProcRow x) { return x.Pid == child.Id; });
                    Check(found != null && found.Name == "promus_test_probe.exe", "规则引擎:找到测试进程 " + (found == null ? "?" : found.Name));
                    Rules.Apply(now, 1000);
                    Check(ProcCtl.GetMemPrio(child.Id) == 2 && ProcCtl.GetPriIndex(child.Id) == 0 && ProcCtl.GetEco(child.Id) == 1, "规则引擎:新进程被套用 内存优先级=2 / CPU=空闲 / 效率模式=开");
                    string e; ProcCtl.SetMemPrio(child.Id, 5, out e);
                    Rules.Apply(now, 1001);
                    Check(ProcCtl.GetMemPrio(child.Id) == 5, "规则引擎:同一进程只套用一次(用户手动改回后不会被反复覆盖)");
                    Config.Cur.RulesEnabled = false; ProcCtl.SetPriIndex(child.Id, 2, out e);
                    Rules.Apply(now, 1002);
                    Check(ProcCtl.GetPriIndex(child.Id) == 2, "规则引擎:关闭开关后不再处理");
                }
                finally { try { child.Kill(); } catch { } child.Dispose(); try { File.Delete(probe); } catch { } }

                // ---- 自动策略决策 ----
                Config cfg = new Config();
                cfg.AutoEnabled = true; cfg.AutoAvailPct = 10; cfg.AutoHoldSec = 3; cfg.AutoCooldownSec = 60; cfg.GameGuard = true;
                cfg.AutoProfile = 0; cfg.TrimMinMB = 60000; cfg.AutoCommitPct = 85;   // 修剪阈值设到不可能命中,使清理动作本身为空操作
                Config.Cur = cfg; cfg.RebuildSets();
                FgInfo desk = new FgInfo(); FgInfo game = new FgInfo(); game.Fullscreen = true; game.Name = "game.exe";
                List<ProcRow> none = new List<ProcRow>();
                MemSnap low = Snap(64, 4, 30, 2);   // 可用 6.25%
                Auto.Tick(low, desk, none, 0);
                Check(Auto.Status.Contains("0/3"), "自动策略:条件刚满足,开始计时(\"" + Auto.Status + "\")");
                Auto.Tick(low, desk, none, 2);
                Check(Auto.Status.Contains("2/3") && !Cleaner.Busy, "自动策略:持续时间未到不动手(\"" + Auto.Status + "\")");
                Auto.Tick(low, game, none, 3.5);
                Check(Auto.Status.Contains("游戏守护"), "自动策略:全屏游戏中 + 紧张 → 避让(\"" + Auto.Status + "\")");
                CleanReport before = Cleaner.Last;
                Auto.Tick(low, desk, none, 4);
                Check(Auto.Status.Contains("正在自动清理"), "自动策略:回到桌面且持续满足 → 触发(\"" + Auto.Status + "\")");
                for (int i = 0; i < 100 && (Cleaner.Busy || Cleaner.Last == before); i++) Thread.Sleep(100);
                Check(Cleaner.Last != null && Cleaner.Last != before && Cleaner.Last.Source.StartsWith("自动/温和"), "自动策略:确实执行了清理,来源=" + (Cleaner.Last == null ? "无" : Cleaner.Last.Source));
                Auto.Tick(low, desk, none, 10);
                Check(Auto.Status.Contains("冷却"), "自动策略:冷却期内不重复触发(\"" + Auto.Status + "\")");
                Auto.Tick(Snap(64, 40, 30, 0), desk, none, 80);
                Check(Auto.Status.Contains("监视中"), "自动策略:内存恢复后回到监视状态");

                // 危急 + 游戏:只做最温和方案
                string critSrc = null;
                CleanReport b3 = Cleaner.Last;
                Auto.Tick(Snap(64, 1, 30, 3), game, none, 200);
                Auto.Tick(Snap(64, 1, 30, 3), game, none, 204);
                // 必须先等到"新报告出现",再等不忙;只查 Busy 会在清理线程还没启动时误判为已结束
                for (int i = 0; i < 150 && (Cleaner.Last == b3 || Cleaner.Busy); i++) Thread.Sleep(100);
                critSrc = Cleaner.Last == null ? "" : Cleaner.Last.Source;
                Check(critSrc == "自动/温和", "自动策略:危急+游戏中 → 只做温和方案,不做深度(" + critSrc + ")");

                // 提交量只告警、不清理
                string alert = null; Action<string> h = delegate(string m) { alert = m; };
                Auto.Alert += h;
                MemSnap hiCommit = Snap(64, 40, 92, 0);
                CleanReport b2 = Cleaner.Last;
                Auto.Tick(hiCommit, desk, none, 400); Auto.Tick(hiCommit, desk, none, 404);
                Auto.Alert -= h;
                Check(alert != null && alert.Contains("提交量") && Cleaner.Last == b2, "自动策略:提交量过高 → 只告警、不触发清理");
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

        // 新增功能的逻辑层自检
        static void Logic2(List<ProcRow> rows)
        {
            P(""); P("== 新增功能(句柄/提交校准/I/O与亲和性/跑飞/GPU/配置)==");
            const ulong GB = 1073741824UL;

            // ---- 提交量风险校准(纯函数)----
            MemSnap a = Real(64, 161, 150.9);            // 93.6%,实际遇到过的形态
            CommitRisk.Apply(a, true, 181 * GB, 6.5, 0);
            Check(a.CommitLevel <= 1 && a.ExpandBytes >= 16 * GB, "提交校准:页面文件系统管理 + 磁盘宽裕 + 实际只用 6.5% → 93.6% 不构成风险(等级 " + a.CommitLevel + ",可扩容 " + Fmt.Bytes(a.ExpandBytes) + ")");
            MemSnap b = Real(64, 161, 150.9);
            CommitRisk.Apply(b, false, 181 * GB, 6.5, 0);
            Check(b.CommitLevel == 3 && b.ExpandBytes == 0, "提交校准:固定大小页面文件 → 同样的 93.6% 仍判为危险(等级 " + b.CommitLevel + ")");
            MemSnap c1 = Real(64, 161, 150.9);
            CommitRisk.Apply(c1, true, 181 * GB, 6.5, 5.0);
            Check(c1.CommitLevel == 2 && c1.CommitEtaMin > 1.5 && c1.CommitEtaMin < 2.6 && c1.CommitEtaExpMin > 15 && c1.CommitEtaExpMin < 30,
                "提交校准:增速 +5GB/分 → 现有上限约 " + c1.CommitEtaMin.ToString("0.0") + " 分钟到顶、含扩容约 " + c1.CommitEtaExpMin.ToString("0.0") + " 分钟 → 注意级");
            MemSnap c2 = Real(64, 161, 150.9);
            CommitRisk.Apply(c2, true, 181 * GB, 6.5, 14.0);
            Check(c2.CommitLevel == 3, "提交校准:增速 +14GB/分,连扩容后也不到 10 分钟 → 危险级");
            MemSnap c3 = Real(64, 161, 100);
            CommitRisk.Apply(c3, false, 181 * GB, 6.5, 0.01);
            Check(c3.CommitEtaMin < 0 && c3.CommitLevel == 0, "提交校准:几乎不增长 → 不给耗尽时间(" + c3.CommitLevel + ")");
            MemSnap c4 = Real(64, 161, 100);
            CommitRisk.Apply(c4, false, 5 * GB, 80, 0.5);
            Check(c4.CommitEtaMin > 100 && c4.CommitEtaMin < 130, "提交校准:耗尽时间 = 余量 / 增速(" + c4.CommitEtaMin.ToString("0") + " 分钟)");

            // ---- 诊断文案 ----
            List<ProcRow> rs = new List<ProcRow>();
            ProcRow arm = Row("VendorService.exe", 6780); arm.Handles = 1471401; arm.HandleHog = true; rs.Add(arm);
            ProcRow py = Row("python.exe", 91820); py.Commit = 23UL * GB; py.Delta60 = (long)(3.2 * GB); rs.Add(py);
            ProcRow lk = Row("leaky.exe", 1234); lk.Handles = 52000; lk.HandleLeak = true; lk.HandleSlope = 310; rs.Add(lk);
            ProcRow spin = Row("batch.exe", 4321); spin.BusySecs = 3600; spin.CpuPct = 100.0 / Sys.Cores; rs.Add(spin);
            List<Advice> ad = Advisor.Build(a, rs);
            Check(ad.Exists(delegate(Advice x) { return x.Level == 1 && x.Text.Contains("句柄过多") && x.Text.Contains("VendorService") && x.Text.Contains("147.1 万") && x.Text.Contains("占全机"); }), "诊断:点名 147 万句柄的进程并给出占全机比例");
            Check(ad.Exists(delegate(Advice x) { return x.Text.Contains("句柄泄漏") && x.Text.Contains("leaky.exe") && x.Text.Contains("310"); }), "诊断:句柄泄漏给出增速");
            Check(ad.Exists(delegate(Advice x) { return x.Level == 0 && x.Text.Contains("不构成风险") && x.Text.Contains("自动扩容"); }), "诊断:提交量高但有余量时,明确说明\"不构成风险\"及原因");
            Check(ad.Exists(delegate(Advice x) { return x.Text.Contains("过去 60 秒") && x.Text.Contains("python.exe") && x.Text.Contains("+3.2"); }), "诊断:点名过去 60 秒涨得最多的进程");
            Check(ad.Exists(delegate(Advice x) { return x.Text.Contains("后台持续满核") && x.Text.Contains("batch.exe"); }), "诊断:后台持续满核的进程");
            MemSnap hot = Real(64, 161, 150.9); CommitRisk.Apply(hot, false, 181 * GB, 6.5, 0);
            List<Advice> ad2 = Advisor.Build(hot, rs);
            Check(ad2.Exists(delegate(Advice x) { return x.Level == 2 && x.Text.Contains("降不下"); }), "诊断:页面文件固定时,同样数据给出严重级提交量告警");

            // ---- 配置往返(新增项)+ 旧版规则兼容 ----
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
                Check(!l.RunawayAlert && l.RunawayMin == 7 && !l.GlobalHotkeys && !l.ShowGpu && !l.UseNvml && !l.ShowPower && !l.MiniFade && !l.MiniShowVm && !l.MiniShowPf && !l.MiniShowGpu && !l.MiniShowPower && l.MiniW == 333 && l.MiniH == 444, "配置往返:新增的 13 个开关/尺寸");
                Check(!l.ShowVramTop && l.VramMs == 6000 && l.PowerMs == 5000 && l.NvmlMs == 10000 && l.ProcMs == 30000 && l.HiddenMs == 10000 && l.SampleMs == 5000, "配置往返:监看内容与各项刷新间隔(6 项)");
                Check(l.MatchPreset() == -1, "监看档位:这组自定义设置不属于任何档位");
                Check(!l.ShowIo && l.IoMs == 10000 && l.OvHideSet.Contains("hw") && l.OvHideSet.Contains("io") && l.OvHideSet.Count == 2, "配置往返:磁盘/网络开关与间隔、概览隐藏的板块(2 个)");
                Check(!l.MiniShowCpu && !l.MiniShowTop && !l.MiniShowIo && !l.MiniShowSys && !l.MiniShowSpark && l.MiniTier == 2 && !l.MiniTierDrag && !l.MiniTierHover, "配置往返:悬浮窗的 5 个新显示项、形态与两个自动开关");
                Check(!l.ShowThermal && l.ThermalMs == 5000 && !l.ShowFans && l.FanMs == 10000 && !l.MiniShowTemp, "配置往返:温度/风扇的开关、间隔和悬浮窗温度行(5 项)");
                int rsp, rsh; l.OvSize("hw", out rsp, out rsh);
                Check(l.OvOrderText == "hw,now,io" && rsp == 2 && rsh == 333 && l.MiniOrder()[0] == "top" && l.MiniOrder()[1] == "pf" && l.MiniOrder().Count == Config.MiniRowIds.Length, "配置往返:概览板块的顺序、大小,悬浮窗行的顺序");
                File.WriteAllText(Config.FilePath, "procms=1\r\nhiddenms=99999999\r\npowerms=5\r\nvramms=-3\r\n", System.Text.Encoding.UTF8);
                Config.Load();
                Check(Config.Cur.ProcMs == 2000 && Config.Cur.HiddenMs == 120000 && Config.Cur.PowerMs == 1000 && Config.Cur.VramMs == 1000, "配置:刷新间隔越界(过小/过大/负数)被钳制到合法范围");
                File.WriteAllText(Config.FilePath, "usenvml=0\r\n", System.Text.Encoding.UTF8);
                Config.Load();
                Check(Config.Cur.UseNvml && Config.Cur.ShowPower, "配置:旧版 usenvml=0 不再生效,功耗默认开启");
                Config.Cur = c; c.Save(); Config.Load(); l = Config.Cur;
                ProcRule lr = l.FindRule("x.exe");
                Check(lr != null && lr.IoPrio == 2 && lr.Affinity == 3 && lr.MemPrio == 2, "配置往返:规则的 I/O 优先级与 CPU 范围");
                ProcRule old = ProcRule.FromLine("a.exe|3|2|1500|1|1|800");
                Check(old != null && old.MemPrio == 3 && old.TrimOverMB == 800 && old.IoPrio == 0 && old.Affinity == 0, "配置兼容:旧版 7 段规则读入后新增两项为\"不改\"");
            }
            finally { Config.Dir = savedDir; Config.Cur = savedCfg; try { Directory.Delete(tmpDir, true); } catch { } }

            // ---- I/O 优先级 / 亲和性 / 规则(对唯一命名的测试进程)----
            string probe; Process child = StartProbe(out probe);
            try
            {
                int pid = child.Id; string e;
                int io0 = ProcCtl.GetIoPrio(pid);
                Check(io0 == 2, "I/O 优先级:默认值为 正常(读到 " + io0 + ")");
                Check(ProcCtl.SetIoPrio(pid, 1, out e) && ProcCtl.GetIoPrio(pid) == 1, "I/O 优先级:设为 低 并读回" + (e.Length > 0 ? "(" + e + ")" : ""));
                Check(ProcCtl.SetIoPrio(pid, 0, out e) && ProcCtl.GetIoPrio(pid) == 0, "I/O 优先级:设为 极低 并读回" + (e.Length > 0 ? "(" + e + ")" : ""));
                Check(ProcCtl.SetIoPrio(pid, 2, out e) && ProcCtl.GetIoPrio(pid) == 2, "I/O 优先级:恢复 正常 并读回");

                Check(ProcCtl.GetAffPreset(pid) == 0, "亲和性:默认 = 全部核心(读到 " + ProcCtl.GetAffPreset(pid) + ",共 " + Sys.Cores + " 个逻辑核心)");
                string[] labels = ProcCtl.AffLabels();
                P("  预设标签: " + string.Join(" | ", labels));
                for (int k = 1; k <= 3; k++)
                    Check(ProcCtl.SetAffinity(pid, k, out e) && ProcCtl.GetAffPreset(pid) == k, "亲和性:设为 " + labels[k] + " 并读回(掩码 0x" + ProcCtl.AffMask(k).ToString("X") + ")" + (e.Length > 0 ? "(" + e + ")" : ""));
                Check(ProcCtl.SetAffinity(pid, 0, out e) && ProcCtl.GetAffPreset(pid) == 0, "亲和性:恢复全部核心");
                Check((ProcCtl.AffMask(1) & ProcCtl.AffMask(2)) == 0 && (ProcCtl.AffMask(1) | ProcCtl.AffMask(2)) == ProcCtl.AffMask(0), "亲和性:前半与后半不相交、合起来正好是全部");

                ProcRow pr = new ProcRow(); pr.Pid = pid; pr.Name = "promus_test_probe.exe";
                ProcRule rule = new ProcRule(); rule.Name = pr.Name; rule.IoPrio = 2; rule.Affinity = 3;   // I/O=低,CPU 范围=后半
                string msg = ProcCtl.ApplyRule(pr, rule);
                Check(msg != null && ProcCtl.GetIoPrio(pid) == 1 && ProcCtl.GetAffPreset(pid) == 2, "规则:应用 I/O=低 + CPU 范围=后半 → 读回一致");
                string dm = ProcCtl.Demote(pid);
                Check(ProcCtl.GetIoPrio(pid) == 1 && dm.Contains("I/O优先级"), "降级为后台:包含 I/O 优先级 → 低");
                string rs2 = ProcCtl.Restore(pid);
                Check(ProcCtl.GetIoPrio(pid) == 2 && ProcCtl.GetAffPreset(pid) == 0, "恢复默认:I/O 优先级回到正常、CPU 范围回到全部");
            }
            finally { try { child.Kill(); } catch { } child.Dispose(); try { File.Delete(probe); } catch { } }

            // ---- GPU(显存)----
            Stopwatch sw = Stopwatch.StartNew();
            Gpu.Init(); long tInit = sw.ElapsedMilliseconds;
            if (!Gpu.Ok) P("  [跳过] 这台机器没有可读的 GPU Adapter Memory 计数器");
            else
            {
                sw.Restart(); ulong used = 0; for (int i = 0; i < 20; i++) used = Gpu.ReadUsed(); double tUsed = sw.Elapsed.TotalMilliseconds / 20;
                sw.Restart(); Dictionary<int, ulong> per = Gpu.ReadPerProcess(); double tPer = sw.Elapsed.TotalMilliseconds;
                P("  显存总量 " + Fmt.Bytes(Gpu.Total) + ",已用 " + Fmt.Bytes(used) + ";每进程 " + per.Count + " 项");
                P("  耗时:初始化 " + tInit + "ms;读已用 " + tUsed.ToString("0.00") + "ms/次;读每进程 " + tPer.ToString("0.0") + "ms/次");
                Check(Gpu.Total >= (1UL << 30), "显存:总量从注册表读到 " + Fmt.Bytes(Gpu.Total));
                Check(used > 0 && used <= Gpu.Total, "显存:已用量在 0 到总量之间(" + Fmt.Bytes(used) + ")");
                Check(per.Count > 0, "显存:读到每进程占用(" + per.Count + " 个进程)");
                // 口径一致性:各进程的 Local 之和应当贴近显卡自己报告的已用量(用 Dedicated 口径时会是约 1.7 倍)
                ulong sumPer = 0, maxPer = 0; foreach (ulong v in per.Values) { sumPer += v; if (v > maxPer) maxPer = v; }
                ulong used2 = Gpu.ReadUsed();
                if (used2 >= 500UL << 20)
                    Check(sumPer >= used2 / 2 && sumPer <= used2 + used2 / 2, "显存口径:各进程之和 " + Fmt.Bytes(sumPer) + " 贴近适配器已用 " + Fmt.Bytes(used2) + "(允许 ±50%,两次读取不是同一瞬间)");
                else P("  [跳过] 显存已用不足 500MB,口径一致性检查意义不大(已用 " + Fmt.Bytes(used2) + ",各进程之和 " + Fmt.Bytes(sumPer) + ")");
                Check(maxPer <= Gpu.Total, "显存口径:没有任何单个进程超过显卡总量(最大 " + Fmt.Bytes(maxPer) + ")");
            }
            // 排行:按应用名合并、过滤小于 8MB、取不到名字的用 PID
            {
                Dictionary<int, ulong> gp = new Dictionary<int, ulong>();
                gp[1] = 300UL << 20; gp[2] = 200UL << 20; gp[3] = 1UL * GB; gp[4] = 2UL << 20; gp[99] = 50UL << 20;
                List<ProcRow> gr = new List<ProcRow>();
                ProcRow p1 = Row("chrome.exe", 1), p2 = Row("chrome.exe", 2), p3 = Row("python.exe", 3), p4 = Row("tiny.exe", 4);
                gr.Add(p1); gr.Add(p2); gr.Add(p3); gr.Add(p4);
                List<GpuUse> tp = Gpu.TopFrom(gp, gr, 5, 8UL << 20);
                Check(tp.Count == 3 && tp[0].Name == "python.exe" && tp[0].Bytes == 1UL * GB, "显存排行:最大的应用排第一(python.exe 1 GB)");
                Check(tp.Count >= 2 && tp[1].Name == "chrome.exe" && tp[1].Count == 2 && tp[1].Bytes == 500UL << 20, "显存排行:同名进程合并(chrome ×2 = 500 MB)");
                Check(tp.Count == 3 && tp[2].Name == "PID 99", "显存排行:取不到名字的进程用 PID 显示");
                Check(!tp.Exists(delegate(GpuUse x) { return x.Name == "tiny.exe"; }), "显存排行:小于 8 MB 的不列");
                Check(Gpu.TopText(tp, 2, true) == "python 1.00 GB · chrome×2 500 MB", "显存排行:文字格式(\"" + Gpu.TopText(tp, 2, true) + "\")");
                Check(Gpu.TopFrom(null, gr, 3, 0).Count == 0 && Gpu.TopFrom(new Dictionary<int, ulong>(), gr, 3, 0).Count == 0, "显存排行:没有数据时返回空表");
            }
            // ---- 概览板块排版 / 悬浮窗形态分界 / 磁盘网络(纯函数 + 真实读数)----
            {
                Check(BlockHost.ColumnsFor(800) == 1 && BlockHost.ColumnsFor(900) == 2 && BlockHost.ColumnsFor(1450) == 3 && BlockHost.ColumnsFor(2000) == 4, "板块排版:列数随宽度变化(800→1 列、900→2、1450→3、2000→4)");
                int chH;
                BlockPlan[] p1 = BlockHost.Plan(new int[] { 1, 1, 1 }, new int[] { 200, 200, 200 }, new bool[] { true, true, true }, 1000, 700, 10, 2, out chH);
                Check(p1[0].Col == 0 && p1[1].Col == 1 && p1[2].Col == 0 && p1[2].Y == 210 && p1[0].W == 495 && p1[1].X == 505, "板块排版:按顺序放进最靠上的那一列(第 3 块回到第 1 列),列宽 (1000-10)/2");
                Check(chH == 700 && p1[0].H == 200 && p1[2].H == 490 && p1[1].H == 700, "板块排版:每列最底下的可拉伸板块拉到窗口底,上面的保持默认高度(" + p1[0].H + " / " + p1[2].H + " / " + p1[1].H + ")");
                BlockPlan[] p2 = BlockHost.Plan(new int[] { 1, 1, 1 }, new int[] { 400, 400, 400 }, new bool[] { false, false, false }, 600, 500, 10, 1, out chH);
                Check(chH == 1220 && p2[0].H == 400 && p2[2].Y == 820, "板块排版:放不下时保持各自高度,出滚动条(内容高 " + chH + " > 视口 500)");
                BlockPlan[] p3 = BlockHost.Plan(new int[] { 1, 1 }, new int[] { 200, 200 }, new bool[] { false, true }, 400, 700, 10, 1, out chH);
                Check(p3[0].H == 200 && p3[1].H == 490 && chH == 700, "板块排版:只有可拉伸的才往下拉(不可拉伸 " + p3[0].H + ",可拉伸 " + p3[1].H + ")");
                BlockPlan[] p5 = BlockHost.Plan(new int[] { 1, 2, 1 }, new int[] { 200, 100, 150 }, new bool[] { false, false, false }, 1000, 300, 10, 2, out chH);
                Check(p5[1].Span == 2 && p5[1].W == 1000 && p5[1].X == 0 && p5[1].Y == 210 && p5[2].Y == 320 && p5[2].Col == 0, "板块排版:宽占 2 列的卡片横跨两列,放在两列里较低的那条线下面");
                BlockPlan[] p6 = BlockHost.Plan(new int[] { 3 }, new int[] { 100 }, new bool[] { false }, 500, 300, 10, 2, out chH);
                Check(p6[0].Span == 1 && p6[0].W == 500, "板块排版:宽度超过列数时按列数算(只有 1 块时就占满)");
                BlockPlan[] p7 = BlockHost.Plan(new int[] { 1, 1, 2 }, new int[] { 100, 300, 100 }, new bool[] { false, false, true }, 1000, 800, 10, 2, out chH);
                Check(p7[2].Y == 310 && p7[2].H == 490, "板块排版:横跨两列又在最底下的可拉伸卡片也拉到窗口底(" + p7[2].H + ")");
                BlockPlan[] p8 = BlockHost.Plan(new int[] { 1, 1, 2 }, new int[] { 100, 300, 100 }, new bool[] { true, false, false }, 1000, 800, 10, 2, out chH);
                Check(p8[0].H == 300 && p8[2].Y == 310, "板块排版:横跨两列的卡片落在较低的线上时,上面较短的可拉伸卡片往下拉、填满空出来的地方(" + p8[0].H + ")");
                bool noOverlap = true;
                int[] sp4 = { 1, 2, 1, 1, 1, 2, 1, 1, 1, 3, 1 };
                BlockPlan[] p4 = BlockHost.Plan(sp4, new int[] { 190, 250, 166, 260, 172, 190, 190, 320, 230, 200, 300 }, new bool[] { true, true, false, true, false, true, true, true, true, false, true }, 1500, 800, 12, 3, out chH);
                for (int i = 0; i < p4.Length; i++) for (int j = i + 1; j < p4.Length; j++)
                {
                    Rectangle ri = new Rectangle(p4[i].X, p4[i].Y, p4[i].W, p4[i].H), rj = new Rectangle(p4[j].X, p4[j].Y, p4[j].W, p4[j].H);
                    if (ri.IntersectsWith(rj)) noOverlap = false;
                }
                bool inside = true; foreach (BlockPlan bp in p4) if (bp.X < 0 || bp.X + bp.W > 1500 || bp.Y + bp.H > chH) inside = false;
                Check(noOverlap && inside, "板块排版:11 个板块(有的宽占 2、3 列)排成 3 列互不重叠、不出界(内容高 " + chH + ")");

                // 顺序与大小的配置
                string[] ids = { "now", "trend", "map", "diag" };
                List<string> od = Config.Ordered("diag,xx,NOW,diag", ids);
                Check(string.Join(",", od.ToArray()) == "diag,now,trend,map", "板块顺序:按保存的顺序,未知的丢掉、重复的去掉、大小写不敏感、缺的按默认补在后面(" + string.Join(",", od.ToArray()) + ")");
                Check(string.Join(",", Config.Ordered("", ids).ToArray()) == "now,trend,map,diag", "板块顺序:没保存过 = 默认顺序");
                Config os = new Config(); os.SetOvSize("hw", 2, 320); os.SetOvSize("trend", 1, 250);
                int osp, osh; os.OvSize("hw", out osp, out osh);
                Check(osp == 2 && osh == 320 && os.OvSizeText == "hw:2:320,trend:1:250", "板块大小:记下宽占几列和高度(\"" + os.OvSizeText + "\")");
                os.SetOvSize("trend", 1, 0); os.OvSize("trend", out osp, out osh);
                Check(osp == 1 && osh == 0 && os.OvSizeText == "hw:2:320", "板块大小:改回默认(1 列、默认高)就从配置里去掉");
                Check(Config.ParseSizes("a:9:99999,b:x:-5,bad,c:2").Count == 2 && Config.ParseSizes("a:9:99999")["a"][0] == 4 && Config.ParseSizes("a:9:99999")["a"][1] == 2000 && Config.ParseSizes("b:x:-5")["b"][0] == 1, "板块大小:越界的值被钳制(列 1~4,高度 0~2000),格式不对的跳过");
                Check(string.Join(",", new Config().MiniOrder().ToArray()) == string.Join(",", Config.MiniRowIds), "悬浮窗行顺序:默认 = 原来的优先级");

                // 一句话结论:优先级、按钮、正常时的数字
                MemSnap h0 = new MemSnap(); h0.Total = 64 * GB; h0.Avail = 40 * GB; h0.CommitLimit = 100 * GB; h0.CommitTotal = 50 * GB; h0.Level = 0; h0.CpuUtil = 18; h0.CpuTempC = 63; h0.VramTotal = 16 * GB; h0.VramUsed = 4 * GB; h0.GpuTempC = 47;
                HeadInfo hi0 = Headline.Build(h0, new List<ProcRow>(), null, null, DateTime.Now);
                Check(hi0.Level == 0 && hi0.Text == "一切正常" && hi0.Action.Length == 0 && hi0.Sub.Contains("CPU 18% 63°C") && hi0.Sub.Contains("显存 25%"), "一句话结论:没事时说「一切正常」,下面一行是关键数字(" + hi0.Sub + ")");
                MemSnap h1 = new MemSnap(); h1.Total = 64 * GB; h1.Avail = 3 * GB; h1.CommitLimit = 100 * GB; h1.CommitTotal = 85 * GB; h1.Level = 2;
                List<ProcRow> hr = new List<ProcRow>(); ProcRow hp = Row("chrome.exe", 7); hp.WS = 8 * GB; hr.Add(hp); ProcRow hq = Row("chrome.exe", 8); hq.WS = 1 * GB; hr.Add(hq);
                HeadInfo hi1 = Headline.Build(h1, hr, null, null, DateTime.Now);
                Check(hi1.Level == 2 && hi1.Text.StartsWith("内存偏紧") && hi1.Kind == "clean" && hi1.Action == "智能清理" && hi1.Sub.Contains("chrome ×2") && hi1.More == 1, "一句话结论:内存紧张排在提交量偏高前面,按钮是「智能清理」,带上最大的程序(" + hi1.Sub + ")");
                h1.Level = 3; HeadInfo hi2 = Headline.Build(h1, hr, null, null, DateTime.Now);
                Check(hi2.Level == 3 && hi2.Text.StartsWith("内存危急"), "一句话结论:内存危急 = 红色");
                MemSnap h3 = new MemSnap(); h3.Total = 64 * GB; h3.Avail = 40 * GB; h3.CommitLimit = 100 * GB; h3.CommitTotal = 50 * GB; h3.VramTotal = 16 * GB; h3.VramUsed = 15 * GB;
                List<GpuUse> hg = new List<GpuUse>(); GpuUse gu = new GpuUse(); gu.Name = "python.exe"; gu.Count = 1; gu.Bytes = 13 * GB; hg.Add(gu);
                HeadInfo hi3 = Headline.Build(h3, new List<ProcRow>(), hg, null, DateTime.Now);
                Check(hi3.Text.StartsWith("显存快满") && hi3.Kind == "gpu" && hi3.Sub.Contains("python"), "一句话结论:显存 ≥90% → 「看显卡」,带上占得最多的(" + hi3.Sub + ")");
                MemSnap h4 = new MemSnap(); h4.Total = 64 * GB; h4.Avail = 40 * GB; h4.CommitLimit = 100 * GB; h4.CommitTotal = 50 * GB; h4.CpuTempC = 99;
                HeadInfo hi4 = Headline.Build(h4, new List<ProcRow>(), null, null, DateTime.Now);
                Check(hi4.Kind == "perf" && hi4.Text.Contains("99°C") && hi4.Text.Contains("降频"), "一句话结论:CPU 99°C → 「看硬件」(" + hi4.Text + ")");
                CleanReport hcr = new CleanReport(); hcr.Time = DateTime.Now.AddSeconds(-5); hcr.Before = new MemSnap(); hcr.Before.Avail = 10 * GB; hcr.After = new MemSnap(); hcr.After.Avail = 12 * GB; hcr.Source = "手动/智能";
                HeadInfo hi5 = Headline.Build(h0, new List<ProcRow>(), null, hcr, DateTime.Now);
                Check(hi5.Text.StartsWith("刚清理完") && hi5.Sub.StartsWith("+2.00 GB"), "一句话结论:刚清理完的 20 秒内显示清理效果(" + hi5.Text + " " + hi5.Sub + ")");
                HeadInfo hi6 = Headline.Build(h0, new List<ProcRow>(), null, hcr, DateTime.Now.AddSeconds(30));
                Check(hi6.Text == "一切正常", "一句话结论:过了 20 秒回到平时的结论");
                ProcRow lkp = Row("leaky.exe", 9); lkp.Leak = true; lkp.LeakSlope = 12; lkp.Commit = 3 * GB;
                HeadInfo hi7 = Headline.Build(h0, new List<ProcRow> { lkp }, null, null, DateTime.Now);
                Check(hi7.Kind == "proc-leak" && hi7.Text.Contains("leaky.exe"), "一句话结论:疑似泄漏 → 「看进程」并按泄漏排序");

                // 可拖动排序的勾选列表
                ReorderList rl = new ReorderList(); int oc = 0; string cid = ""; bool cv = false;
                rl.OrderChanged += delegate { oc++; }; rl.CheckChanged += delegate(string id, bool v) { cid = id; cv = v; };
                rl.SetItems(new List<ReorderList.Item> { new ReorderList.Item("a", "A", true), new ReorderList.Item("b", "B", false), new ReorderList.Item("c", "C", true) });
                rl.MoveItem("c", 0);
                Check(string.Join(",", rl.Order().ToArray()) == "c,a,b" && oc == 1, "排序列表:把 c 拖到最前 → c,a,b,并通知一次");
                rl.MoveItem("c", 0); Check(oc == 1, "排序列表:拖回原位不通知");
                rl.Toggle("b"); Check(cid == "b" && cv && rl.IsChecked("b"), "排序列表:点一下切换勾选");
                rl.Dispose();

                Config oh = new Config(); oh.SetOvHidden("hw", true); oh.SetOvHidden("io", true); oh.SetOvHidden("hw", true);
                Check(oh.OvHideSet.Contains("hw") && oh.OvHideSet.Contains("io") && oh.OvHideSet.Count == 2, "板块开关:隐藏集合不重复");
                oh.SetOvHidden("hw", false);
                Check(!oh.OvHideSet.Contains("hw") && oh.OvHideText == "io", "板块开关:重新显示后从集合和文本里去掉(\"" + oh.OvHideText + "\")");

                // 占用最大的进程(合并 + 排序 + 过滤)
                List<ProcRow> tr = new List<ProcRow>();
                ProcRow t1 = Row("chrome.exe", 1), t2 = Row("chrome.exe", 2), t3 = Row("Code.exe", 3), t4 = Row("idle.exe", 4);
                t1.WS = 300UL << 20; t2.WS = 200UL << 20; t3.WS = 400UL << 20; t4.WS = 10UL << 20; t1.CpuPct = 2.0; t2.CpuPct = 1.5; t3.CpuPct = 0.4; t4.CpuPct = 0.0;
                tr.Add(t1); tr.Add(t2); tr.Add(t3); tr.Add(t4);
                List<TopItem> tm1, tc1; MainForm.TopLists(tr, 64UL * GB, 3, out tm1, out tc1);
                Check(tm1.Count == 3 && tm1[0].Name == "chrome.exe" && tm1[0].Count == 2 && tm1[1].Name == "Code.exe", "占用最大的进程:同名合并后按内存排序(chrome ×2 共 500 MB 排第一)");
                Check(tc1.Count == 2 && tc1[0].Name == "chrome.exe" && Math.Abs(tc1[0].Frac - Math.Min(1.0, 3.5 * Sys.Cores / 100.0)) < 0.001, "占用最大的进程:CPU 按合计排序,占用不到 0.3% 的不列(" + tc1.Count + " 项)");

                // 悬浮窗形态分界(和 Stilla的拖动变形同一套思路)
                Check(MiniForm.DragTier(300, 420) == 0 && MiniForm.DragTier(300, 150) == 1 && MiniForm.DragTier(200, 400) == 1 && MiniForm.DragTier(300, 40) == 2 && MiniForm.DragTier(60, 60) == 3, "悬浮窗形态分界:大面板 / 迷你面板 / 灵动岛 / 气泡");
                Check(MiniForm.NextTier(300, 210, 1) == 1 && MiniForm.NextTier(300, 222, 1) == 0 && MiniForm.NextTier(300, 150, 0) == 1, "悬浮窗形态迟滞:往大了拖要多拖 14 才换档,往小了拖立即换");
                Check(MiniForm.NextTier(300, 60, 3) == 2 && MiniForm.NextTier(300, 74, 3) == 1 && MiniForm.NextTier(80, 80, 3) == 3, "悬浮窗形态迟滞:气泡往外拖,(300,60) 因迟滞还是灵动岛,(300,74) 才变迷你面板,(80,80) 仍是气泡");

                Check(IoStats.Rate(-1) == "—" && IoStats.Rate(512) == "512 B/s" && IoStats.Rate(2048) == "2 KB/s" && IoStats.Rate(5 * 1048576.0) == "5.0 MB/s" && IoStats.Rate(50 * 1048576.0) == "50 MB/s", "磁盘/网络速率文字(\"" + IoStats.Rate(5 * 1048576.0) + "\" / \"" + IoStats.Rate(2048) + "\")");
                Check(Uptime.Text(3UL * 86400000UL + 4UL * 3600000UL) == "3 天 4 时" && Uptime.Text(5UL * 3600000UL + 12UL * 60000UL) == "5 时 12 分" && Uptime.Text(12UL * 60000UL) == "12 分", "开机时长文字");
                bool haveDisk = false, haveNet = false;
                try { haveDisk = PerformanceCounterCategory.Exists("PhysicalDisk"); haveNet = PerformanceCounterCategory.Exists("Network Interface"); } catch { }
                if (haveDisk)
                {
                    IoStats.Read(); System.Threading.Thread.Sleep(1200);
                    IoReading ir = IoStats.Read();
                    P("  磁盘/网络: " + (ir == null ? "-" : "读 " + IoStats.Rate(ir.DiskReadBps) + " 写 " + IoStats.Rate(ir.DiskWriteBps) + " 繁忙 " + ir.DiskBusyPct.ToString("0") + "% · 网络 ↓" + IoStats.Rate(ir.NetRecvBps) + " ↑" + IoStats.Rate(ir.NetSentBps) + " (" + ir.NetName + ")"));
                    Check(ir != null && ir.DiskReadBps >= 0 && ir.DiskWriteBps >= 0 && ir.DiskBusyPct >= 0 && ir.DiskBusyPct <= 100, "磁盘吞吐:读到读/写速率和繁忙度(0~100%)");
                    if (haveNet) Check(ir != null && ir.NetRecvBps >= 0 && ir.NetSentBps >= 0 && ir.NetName.Length > 0, "网络吞吐:读到最忙网卡的收/发速率(" + (ir == null ? "" : ir.NetName) + ")");
                    Stopwatch iw = new Stopwatch(); double ioMs = 0; int inn = 40;
                    for (int i = 0; i < inn; i++) { iw.Reset(); iw.Start(); IoStats.Read(); iw.Stop(); ioMs += iw.Elapsed.TotalMilliseconds; System.Threading.Thread.Sleep(20); }
                    P("  读取耗时(每次): 磁盘+网络吞吐 " + (ioMs / inn).ToString("0.00") + " ms(整机忙时会慢几倍)");
                    Check(ioMs / inn < 100, "磁盘/网络读取开销:单次没有病态地慢");
                }
                else P("  [跳过] 没有\"PhysicalDisk\"计数器");
                Check(Uptime.Ms() > 60000UL, "开机时长:读到 " + Uptime.Text(Uptime.Ms()));
            }            // ---- 监看档位(纯函数)----
            {
                Config pc0 = new Config();
                Check(pc0.MatchPreset() == 1, "监看档位:默认设置 = 均衡");
                for (int pi = 0; pi < Config.PresetNames.Length; pi++) { Config pc = new Config(); pc.ApplyPreset(pi); Check(pc.MatchPreset() == pi, "监看档位:应用「" + Config.PresetNames[pi] + "」后能被识别回来"); }
                Config pcs = new Config(); pcs.ApplyPreset(2);
                pcs.VramMs = 30000;     // 排行是关着的,它的间隔不该影响判断
                pcs.NvmlMs = 1000;      // NVML 也是关着的
                Check(pcs.MatchPreset() == 2, "监看档位:关掉的项目改它的间隔,仍是「省资源」");
                pcs.ProcMs = 5000; Check(pcs.MatchPreset() == -1, "监看档位:改了开着的项目(进程表间隔)就变成自定义");
                Config pcb = new Config(); pcb.UseNvml = false; Check(pcb.MatchPreset() == -1, "监看档位:均衡里关掉 NVML → 自定义");
                Config pcr = new Config(); pcr.ApplyPreset(0);
                Check(pcr.ProcMs == 2000 && pcr.SampleMs == 1000 && pcr.UseNvml && pcr.ShowVramTop && pcr.ShowFans && pcr.FanMs == 1000, "监看档位:实时 = 全开(含风扇 1 秒)、进程表 2 秒");
                Config pcsv = new Config(); pcsv.ApplyPreset(2);
                Check(pcsv.SampleMs == 2000 && !pcsv.ShowVramTop && !pcsv.UseNvml && pcsv.ProcMs == 10000 && pcsv.HiddenMs == 10000 && !pcsv.ShowFans && pcsv.ThermalMs == 5000, "监看档位:省资源 = 2 秒基础、关排行/GPU 功耗/风扇、温度 5 秒、进程表/托盘 10 秒");
            }
            // ---- 温度 / 风扇 / 逐核心(纯函数)----
            {
                Check(AsusFans.Decode(0x00010028) == 4000, "风扇解码:0x00010028 → 4000 rpm(低 16 位 × 100)");
                Check(AsusFans.Decode(0xFFFFFFFE) == -1 && AsusFans.Decode(0xFFFFFFFF) == -1, "风扇解码:固件返回\"不支持\"(0xFFFFFFFE)→ 读不到,不当成 0 转");
                Check(AsusFans.Decode(0x00010000) == 0, "风扇解码:设备存在、转速 0 → 停转(0 rpm)");
                Check(AsusFans.Decode(0x00000000) == -1, "风扇解码:既不存在也没转速 → 读不到");
                Check(AsusFans.Decode(0x0001FFFF) == -1, "风扇解码:大得离谱的数(>20000 rpm)→ 当作读不到,不显示假数");
                Check(Nvml.ThrottleText(0) == "无(全速)" && Nvml.ThrottleText(0x1).Contains("空闲") && !Nvml.ThrottleActive(0x1), "GPU 降速原因:0 = 全速,0x1 = 空闲(不算降速)");
                ulong thr = 0x4C;        // 用户机器上断电前最后一秒见过的值:软件功耗墙 + 硬件降速 + 硬件过热降速
                Check(Nvml.ThrottleActive(thr) && Nvml.ThrottleText(thr) == "软件功耗墙 + 硬件降速 + 硬件过热降速", "GPU 降速原因:0x4C 解码为 \"" + Nvml.ThrottleText(thr) + "\"");
                Check(Thermal.CpuLevel(75) == 0 && Thermal.CpuLevel(92) == 2 && Thermal.CpuLevel(99) == 3, "温度等级:CPU 75°C 正常 / 92°C 偏高 / 99°C 贴近降频线");
                Check(Thermal.GpuLevel(60, 87) == 0 && Thermal.GpuLevel(78, 87) == 2 && Thermal.GpuLevel(85, 87) == 3, "温度等级:GPU 以它自己的降速线(87°C)为准");
                MemSnap tm = new MemSnap(); tm.CpuTempC = 98.6; tm.GpuTempC = 47; tm.GpuTempSlowC = 87; tm.Fan1Rpm = 4000; tm.Fan2Rpm = 3800;
                string tmain, tsub; int tlv; Thermal.RowText(tm, out tmain, out tsub, out tlv);
                Check(tmain == "CPU 99°C · GPU 47°C" && tsub == "风扇 4000 / 3800 rpm" && tlv == 3, "温度行文字:\"" + tmain + "\" / \"" + tsub + "\"(等级 " + tlv + ")");
                MemSnap tn = new MemSnap(); string a1, a2; int a3; Thermal.RowText(tn, out a1, out a2, out a3);
                Check(a1 == "" && a2 == "", "温度行文字:什么都没读到时为空(不显示这一行)");
                double[] mu, mf;
                Cores.Merge(new double[] { 10, 30, 100, 50 }, new double[] { 4000, 4200, 5000, 5000 }, new int[][] { new int[] { 0, 1 }, new int[] { 2, 3 } }, out mu, out mf);
                Check(mu.Length == 2 && Math.Abs(mu[0] - 20) < 0.01 && Math.Abs(mu[1] - 75) < 0.01 && Math.Abs(mf[0] - 4100) < 0.01, "逐核心合并:按拓扑把 4 个逻辑处理器合成 2 个物理核心(20% / 75%,4100 MHz)");
                Cores.Merge(new double[] { 10, 250 }, new double[] { 1000, 2000 }, null, out mu, out mf);
                Check(mu.Length == 2 && mu[1] == 100, "逐核心合并:没有拓扑信息时按逻辑处理器一格一个,占用封顶 100");
                if (!Sys.IsAdmin)
                {
                    int[] fr; bool okf = AsusFans.Read(out fr);
                    // 不是 ASUS 的机器:原因是"仅支持 ASUS 主板"(同样不碰接口);ASUS 的机器:原因是要管理员权限
                    bool whyOk = AsusFans.IsAsusBoard() ? AsusFans.Status.Contains("管理员") : AsusFans.Status.StartsWith("仅支持 ASUS");
                    Check(!okf && fr[0] == -1 && whyOk && AsusFans.Reads == 0, "风扇:非管理员时不去碰 ASUS 接口,给出原因(\"" + AsusFans.Status + "\")");
                    // System.Management 这条路径只能在管理员下读到数据;非管理员时至少验证:程序集能加载、WMI 类名能解析到"拒绝访问"(而不是找不到类/崩溃),并量它的内存代价
                    Process me3 = Process.GetCurrentProcess();
                    Func<long> priv3 = delegate { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); me3.Refresh(); return me3.PrivateMemorySize64; };
                    long wb0 = priv3(); string wmiWhy = "";
                    try { AsusWmi.Query(AsusFans.Ids); } catch (Exception wex) { wmiWhy = wex.GetType().Name + ": " + wex.Message; }
                    long wb1 = priv3();
                    P("  ASUS WMI(非管理员)结果: " + wmiWhy + ";加载 System.Management 并连 WMI 后私有内存 " + ((wb1 - wb0) >= 0 ? "+" : "") + ((wb1 - wb0) / 1048576.0).ToString("0.0") + " MB");
                    Check(wmiWhy.Length > 0 && !wmiWhy.Contains("NullReference") && !wmiWhy.Contains("TypeLoad") && !wmiWhy.Contains("FileNotFound"), "风扇:WMI 路径非管理员时抛的是权限/访问类错误(" + wmiWhy + "),程序集和类名没有问题");
                }
                else P("  [跳过] 当前是管理员,不测\"非管理员不碰接口\"这一条");
            }
            // ---- 温度 / 逐核心:真实读数 ----
            {
                bool haveTz = false, haveCpu = false;
                try { haveTz = PerformanceCounterCategory.Exists("Thermal Zone Information"); } catch { }
                try { haveCpu = PerformanceCounterCategory.Exists("Processor Information"); } catch { }
                if (haveTz)
                {
                    double tmax; double[] tz;
                    bool okz = Thermal.ReadZones(out tmax, out tz);
                    P("  CPU 热区: " + (tz == null ? "-" : string.Join(" / ", Array.ConvertAll(tz, delegate(double x) { return x.ToString("0.0"); }))) + " °C");
                    Check(okz && tmax > 15 && tmax < 125 && tz.Length >= 1, "CPU 温度:读到热区温度 " + tmax.ToString("0.0") + "°C(在 15~125°C 之间)");
                }
                else P("  [跳过] 没有\"Thermal Zone Information\"计数器");
                int[][] grp = CpuTopo.Groups();
                if (grp != null)
                {
                    int covered = 0; bool sane = true; foreach (int[] g2 in grp) { covered += g2.Length; if (g2.Length < 1 || g2.Length > 2) sane = false; }
                    P("  CPU 拓扑: 物理核心 " + grp.Length + " 个,逻辑处理器 " + covered + " 个(环境报告 " + Environment.ProcessorCount + ")");
                    Check(sane && covered == Environment.ProcessorCount, "CPU 拓扑:每个物理核心含 1~2 个逻辑处理器,合计 = 逻辑处理器数");
                }
                else P("  [跳过] 读不到 CPU 拓扑");
                if (haveCpu)
                {
                    Cores.Read();
                    System.Threading.Thread.Sleep(1200);
                    CoreReading cr0 = Cores.Read();
                    Check(cr0 != null && cr0.LogUtil.Length == Environment.ProcessorCount, "逐核心:读到 " + (cr0 == null ? 0 : cr0.LogUtil.Length) + " 个逻辑处理器的占用/频率");
                    if (cr0 != null)
                    {
                        bool freqOk = true, utilOk = true;
                        for (int i = 0; i < cr0.LogFreq.Length; i++) { if (cr0.LogFreq[i] < 400 || cr0.LogFreq[i] > 8000) freqOk = false; if (cr0.LogUtil[i] < 0 || cr0.LogUtil[i] > 400) utilOk = false; }
                        Check(freqOk && utilOk && cr0.FreqMHz > 400 && cr0.FreqMHz < 8000, "逐核心:频率 " + cr0.FreqMHz.ToString("0") + " MHz(整体)和各核心都在合理范围,占用没有离谱值");
                        if (grp != null) { double[] gu, gf; Cores.Merge(cr0.LogUtil, cr0.LogFreq, grp, out gu, out gf); Check(gu.Length == grp.Length, "逐核心:合并后 " + gu.Length + " 个物理核心"); }
                    }
                }
                else P("  [跳过] 没有\"Processor Information\"计数器");
                // 温度 + 逐核心每次读取的耗时(进程内计时,只给读取本身计时)
                if (haveTz && haveCpu)
                {
                    Stopwatch tw = new Stopwatch(); double zMs = 0, cMs = 0; int tn2 = 60;
                    for (int i = 0; i < tn2; i++)
                    {
                        double zz; double[] zl; tw.Reset(); tw.Start(); Thermal.ReadZones(out zz, out zl); tw.Stop(); zMs += tw.Elapsed.TotalMilliseconds;
                        tw.Reset(); tw.Start(); Cores.Read(); tw.Stop(); cMs += tw.Elapsed.TotalMilliseconds;
                        System.Threading.Thread.Sleep(20);
                    }
                    P("  读取耗时(每次): CPU 热区 " + (zMs / tn2).ToString("0.00") + " ms · 逐核心占用/频率 " + (cMs / tn2).ToString("0.00") + " ms(每 1 秒各一次;整机忙时会慢几倍)");
                    Check(zMs / tn2 < 100 && cMs / tn2 < 100, "温度/逐核心读取开销:单次没有病态地慢");
                }
                bool haveEm2 = false; try { haveEm2 = PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                if (haveEm2 && grp != null)
                {
                    double q0, q1;
                    Power.ReadCpu(out q0, out q1); System.Threading.Thread.Sleep(1200); bool okc2 = Power.ReadCpu(out q0, out q1);
                    double[] cw = Power.CoreW; double sumw = 0; int okn = 0;
                    if (cw != null) foreach (double w in cw) if (w >= 0) { sumw += w; okn++; }
                    P("  逐核心功耗: " + (cw == null ? "-" : cw.Length + " 个核心,合计 " + sumw.ToString("0.0") + " W"));
                    Check(okc2 && cw != null && cw.Length == grp.Length && okn == cw.Length, "逐核心功耗:RAPL 的核心数 " + (cw == null ? 0 : cw.Length) + " 与物理核心数 " + grp.Length + " 一致");
                    Check(cw != null && q1 >= 0 && Math.Abs(sumw - q1) < Math.Max(1.0, q1 * 0.02), "逐核心功耗:各核心之和 " + sumw.ToString("0.0") + " W 与\"核心合计\" " + q1.ToString("0.0") + " W 对得上");
                }
            }            // ---- 功耗:整机/其他的换算(纯函数)+ 真实读数 ----
            {
                // 各项监看的常驻内存代价:强制回收之后量私有字节(只看 WS 会把还没回收的垃圾算进去,忽高忽低)
                if (PerformanceCounterCategory.Exists("Energy Meter"))
                {
                    Process me = Process.GetCurrentProcess();
                    Func<long> priv = delegate { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); me.Refresh(); return me.PrivateMemorySize64; };
                    double k0, k1; long mm0 = priv();
                    for (int i = 0; i < 4; i++) { Power.ReadCpu(out k0, out k1); System.Threading.Thread.Sleep(300); }
                    long mm1 = priv(); long mm2 = mm1;
                    bool nv = Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0;
                    if (nv) { Nvml.Init(); int w0, w1, w2, w3; for (int i = 0; i < 4; i++) { Nvml.Read(out w0, out w1, out w2, out w3); System.Threading.Thread.Sleep(100); } mm2 = priv(); }
                    P("  常驻内存(强制回收后的私有字节): 基线 " + (mm0 >> 20) + " MB → 读 CPU 功耗计数器后 " + ((mm1 - mm0) >= 0 ? "+" : "") + ((mm1 - mm0) / 1048576.0).ToString("0.0") + " MB"
                        + (nv ? " → 再加载 NVML 后 " + ((mm2 - mm1) >= 0 ? "+" : "") + ((mm2 - mm1) / 1048576.0).ToString("0.0") + " MB" : ""));
                }
                MemSnap pm = new MemSnap(); pm.BatKnown = true; pm.BatPresent = true; pm.BatDischarging = true; pm.AcOnline = false; pm.BatRateW = -80; pm.CpuW = 40; pm.GpuPowerW = 20;
                Power.Compose(pm);
                Check(Math.Abs(pm.SysW - 80) < 0.01 && Math.Abs(pm.OtherW - 20) < 0.01, "功耗:用电池时 整机 = 放电速率 80 W,其他 = 80 - 40 - 20 = 20 W");
                pm.GpuPowerW = -1; Power.Compose(pm);
                Check(pm.SysW == 80 && pm.OtherW < 0, "功耗:GPU 功耗读不到时只给整机,不编造\"其他\"");
                pm.GpuPowerW = 60; pm.CpuW = 50; Power.Compose(pm);
                Check(pm.OtherW == 0, "功耗:CPU+GPU 超过整机读数(两边不是同一瞬间)时,其他取 0 而不是负数");
                pm.AcOnline = true; pm.GpuPowerW = 20; pm.CpuW = 40; Power.Compose(pm);
                Check(pm.SysW < 0 && pm.OtherW < 0 && Power.BatText(pm).Contains("补电"), "功耗:接着电源时电池放电不等于整机功率,不显示整机(\"" + Power.BatText(pm) + "\")");
                MemSnap pa = new MemSnap(); pa.BatKnown = true; pa.BatPresent = true; pa.AcOnline = true; pa.BatPct = 82; pa.CpuW = 36.6; pa.GpuPowerW = 24; Power.Compose(pa);
                string pmain, psub; Power.RowText(pa, out pmain, out psub);
                Check(pmain == "CPU 37 W · GPU 24 W" && psub == "接电源 · 电池 82% 不充放", "功耗:紧凑卡文字(\"" + pmain + "\" / \"" + psub + "\")");
                pa.BatCharging = true; pa.BatRateW = 45; Check(Power.BatText(pa) == "接电源 · 电池充电 45 W", "功耗:接电源且在充电显示充电功率");
                Check(Power.SectionNote(pa).Contains("读不到"), "功耗:接电源时曲线区块标题说明整机功率读不到(\""+ Power.SectionNote(pa) + "\")");
                MemSnap pb = new MemSnap(); pb.BatKnown = true; pb.BatPresent = true; pb.BatDischarging = true; pb.BatRateW = -55; pb.CpuW = 30; pb.GpuPowerW = 10; Power.Compose(pb);
                Check(Power.SectionNote(pb) == "整机 55 W · 其他 15 W" && Power.SectionNote(pa).Contains("接电源"), "功耗:曲线区块标题的说明(\"" + Power.SectionNote(pb) + "\")");
                Check(!Power.Any(new MemSnap()) && Power.Any(pa), "功耗:什么都没读到时不显示功耗行");
                MemSnap pu = new MemSnap(); pu.CpuW = 30; string umain, usub; Power.RowText(pu, out umain, out usub);
                Check(umain == "CPU 30 W" && usub == "", "功耗:关掉\"CPU 功耗与电池\"(没读电池)时,不会冒出\"没有电池\"之类的假话(\"" + usub + "\")");

                BatInfo bi = Power.ReadBattery();
                if (bi.Present)
                {
                    Check(bi.Pct >= 0 && bi.Pct <= 100 && bi.MaxMWh > 0 && bi.RemMWh <= bi.MaxMWh * 1.2, "电池:读到电量 " + bi.Pct + "%(" + bi.RemMWh + "/" + bi.MaxMWh + " mWh)");
                    Check(!(bi.Charging && bi.Discharging), "电池:充电与放电标志不会同时为真");
                    Check(bi.Ac || bi.Discharging || bi.RateW == 0, "电池:没接电源时在放电");
                    P("  电池实况: " + (bi.Ac ? "接电源" : "用电池") + " 充电=" + bi.Charging + " 放电=" + bi.Discharging + " 功率=" + bi.RateW.ToString("0.0") + " W");
                }
                else P("  [跳过] 没有电池,电池读数检查不适用");
                double pk, cr;
                bool haveEm = false;
                try { haveEm = PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                if (haveEm)
                {
                    Power.ReadCpu(out pk, out cr);                    // 第一次只建立基准
                    System.Threading.Thread.Sleep(1300);
                    bool okc = Power.ReadCpu(out pk, out cr);
                    P("  CPU 封装功耗 " + pk.ToString("0.0") + " W,核心合计 " + cr.ToString("0.0") + " W");
                    Check(okc && pk > 1 && pk < 400, "CPU 功耗:读到封装功耗在合理范围(" + pk.ToString("0.0") + " W)");
                    Check(cr < 0 || (cr <= pk + 0.01 && cr >= 0), "CPU 功耗:核心合计不超过封装功耗(" + cr.ToString("0.0") + " ≤ " + pk.ToString("0.0") + ")");
                }
                else P("  [跳过] 这台机器没有\"Energy Meter\"计数器,CPU 功耗不可用");
                // 每次读取的耗时(决定了功耗显示的额外开销)
                if (haveEm)
                {
                    Stopwatch bw = new Stopwatch(); int bn = 100; double cpuMs = 0, worst = 0;
                    for (int i = 0; i < bn; i++)
                    {
                        bw.Reset(); bw.Start(); Power.ReadCpu(out pk, out cr); bw.Stop();       // 只给读取本身计时,不含 Sleep
                        cpuMs += bw.Elapsed.TotalMilliseconds; worst = Math.Max(worst, bw.Elapsed.TotalMilliseconds);
                        System.Threading.Thread.Sleep(20);
                    }
                    double perCpu = cpuMs / bn;
                    bw.Reset(); bw.Start(); for (int i = 0; i < bn; i++) Power.ReadBattery(); double perBat = bw.Elapsed.TotalMilliseconds / bn;
                    double perNv = -1;
                    if (Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0) Nvml.Init();
                    if (Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0 && Nvml.Available)
                    { int nvA, nvB, nvC, nvD; bw.Reset(); bw.Start(); for (int i = 0; i < bn; i++) Nvml.Read(out nvA, out nvB, out nvC, out nvD); perNv = bw.Elapsed.TotalMilliseconds / bn; }
                    P("  读取耗时(每次): CPU 能耗计数器 " + perCpu.ToString("0.00") + " ms,最慢 " + worst.ToString("0.0") + " ms(每 1 秒一次) · 电池 " + perBat.ToString("0.000") + " ms(每 3 秒) · NVML " + (perNv < 0 ? "未测" : perNv.ToString("0.00") + " ms(每 2 秒)"));
                    Check(perCpu < 100 && perBat < 5, "功耗读取开销:单次没有病态地慢(空闲时约 2~3 ms;整机忙时会到十几~几十 ms,所以阈值放宽到 100 ms)");
                }
            }
            // ---- 快照对比(纯函数)----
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
            Check(df.Count > 0 && df[0].Name == "game.exe" && gm.CountA == 0 && gm.DWs == (long)(8UL * GB), "快照对比:新出现的 game.exe 排第一,增量 +8 GB");
            Check(ch != null && ch.CountA == 2 && ch.CountB == 3 && ch.DWs == (500L << 20), "快照对比:同名进程合并(chrome ×2 → ×3,工作集 +500 MB)");
            Check(go != null && go.CountB == 0 && go.DWs == -(300L << 20), "快照对比:已退出的进程也列出(-300 MB)");
            Check(!df.Exists(delegate(DiffRow x) { return x.Name == "notepad.exe"; }), "快照对比:变化小于 32 MB 的进程被过滤");
            bool sorted = true; for (int i = 1; i < df.Count; i++) if (df[i - 1].Score < df[i].Score) sorted = false;
            Check(sorted, "快照对比:按变化量从大到小排序");

            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--nvml") >= 0)
            {
                Nvml.Init();
                int w, mhz, tc, ut; bool okr = Nvml.Read(out w, out mhz, out tc, out ut);
                P("  NVML: 可用=" + Nvml.Available + "  功耗 " + w + "W  频率 " + mhz + "MHz  温度 " + tc + "°C  利用率 " + ut + "%");
                Check(Nvml.Available && okr && w > 0 && mhz > 0, "NVML:读到功耗/频率");
            }
        }

        // 端到端泄漏检测:启动一个持续吃内存的子进程,把采样间隔调小,看是否被识别
        static void LeakE2E()
        {
            P(""); P("== 泄漏检测端到端 ==");
            double s0 = ProcessTable.SampleEveryS; int m0 = ProcessTable.MinSamples; double g0 = ProcessTable.MinGrowthMB;
            ProcessTable.SampleEveryS = 0.5; ProcessTable.MinSamples = 8; ProcessTable.MinGrowthMB = 20;
            Process leaker = null, steady = null, hleaker = null, spinner = null;
            // 日志写到临时目录,避免把测试进程的告警写进用户的日志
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
                P("持续分配进程的斜率 " + slope.ToString("0") + " MB/分;句柄增速 " + hslope.ToString("0") + " 个/分;满核累计 " + spinSecs.ToString("0.0") + " 秒");
                Check(leakFlagged, "持续吃内存的子进程被标记为疑似泄漏(用时 " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s)");
                Check(!steadyFlagged, "内存稳定的对照子进程没有被误标(内存泄漏/句柄泄漏都没有)");
                Check(delta60 > 50L * 1048576, "近 60 秒增量:持续分配进程 +" + (delta60 / 1048576) + " MB");
                // 新进程启动的头几秒自己也会涨(加载模块),所以只要求"远小于泄漏进程"
                Check(Math.Abs(steadyDelta) < 100L * 1048576 && Math.Abs(steadyDelta) < delta60 / 2, "近 60 秒增量:对照进程(" + (steadyDelta / 1048576) + " MB)远小于泄漏进程(" + (delta60 / 1048576) + " MB)");
                Check(handleFlagged && hslope > 100, "持续创建句柄的子进程被标记为句柄泄漏(增速 " + hslope.ToString("0") + " 个/分)");
                Check(spinBusy, "死循环子进程被识别为后台持续满核(累计 " + spinSecs.ToString("0.0") + " 秒)");
                Check(runawayMsg != null, "跑飞提醒:阈值 5 秒时触发了提醒 —— " + (runawayMsg == null ? "未触发" : runawayMsg.Substring(0, Math.Min(60, runawayMsg.Length)) + "…"));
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
