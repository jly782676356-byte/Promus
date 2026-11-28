using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Promus
{
    // 显卡页的逻辑自检:偏好解析/组合、注册表读写与撤销(只用测试键,不碰真实的 UserGpuPreferences)、
    // 撤销文件能被系统导入、按应用汇总与状态判断(用合成的进程和显存数据)
    internal static partial class SelfTest
    {
        static ProcRow PR(int pid, string name) { ProcRow r = new ProcRow(); r.Pid = pid; r.Name = name; r.CreateTime = 1000 + pid; return r; }
        const ulong MB1 = 1048576UL;

        static void GpuPrefTests()
        {
            P(""); P("== 显卡偏好(显卡页)==");
            Check(GpuPref.Parse("GpuPreference=1;") == 1 && GpuPref.Parse("GpuPreference=2;") == 2 && GpuPref.Parse("GpuPreference=0;") == 0, "解析:0 / 1 / 2");
            Check(GpuPref.Parse(null) == 0 && GpuPref.Parse("") == 0 && GpuPref.Parse("SwapEffectUpgradeEnable=1;") == 0 && GpuPref.Parse("GpuPreference=9;") == 0 && GpuPref.Parse("gpupreference=1") == 1
                && GpuPref.Parse("SwapEffectUpgradeEnable=1;GpuPreference=2;") == 2, "解析:空 / 没有该项 / 非法值 = 默认;大小写不敏感;别的项在前也能找到");
            Check(GpuPref.Compose("", 1) == "GpuPreference=1;" && GpuPref.Compose("GpuPreference=2;", 1) == "GpuPreference=1;" && GpuPref.Compose("", 2) == "GpuPreference=2;", "组合:新增 / 覆盖,格式与 Windows 写的一致");
            Check(GpuPref.Compose("SwapEffectUpgradeEnable=1;GpuPreference=2;", 1) == "GpuPreference=1;SwapEffectUpgradeEnable=1;", "组合:保留其他项");
            Check(GpuPref.Compose("GpuPreference=1;", 0) == null && GpuPref.Compose("", 0) == null, "组合:恢复默认且没有别的项 → 删除这个值");
            Check(GpuPref.Compose("GpuPreference=1;SwapEffectUpgradeEnable=1;", 0) == "SwapEffectUpgradeEnable=1;", "组合:恢复默认但还有别的项 → 只去掉 GpuPreference");

            // ---- 注册表读写(测试键)----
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
                List<PrefChange> c1 = GpuPref.Apply(new string[] { A, B, B, GpuPref.GlobalName, "" }, GpuPref.Saving, "测试:设节能", out err);
                string undo1 = GpuPref.LastUndoFile;
                Dictionary<string, string> now = GpuPref.ReadAll();
                Check(err == "" && c1.Count == 2, "写入:两条(重复的、全局设置名、空名都不算)");
                Check(now[A] == "GpuPreference=1;SwapEffectUpgradeEnable=1;" && now[B] == "GpuPreference=1;", "写入:改了 GpuPreference、保留别的项,新条目格式正确");
                Check(!now.ContainsKey(GpuPref.GlobalName), "读取:全局设置(Auto HDR 等)不当成应用");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(GpuPref.SubKey))
                    Check(k != null && (string)k.GetValue(GpuPref.GlobalName) == "AutoHDREnable=1;", "全局设置(Auto HDR)没被动过");
                Check(GpuPref.Apply(new string[] { A }, GpuPref.Saving, "测试:重复", out err).Count == 0 && err == "", "重复设同一个偏好:不记录、不写");

                string txt = File.Exists(undo1) ? File.ReadAllText(undo1) : "";
                Check(txt.StartsWith("Windows Registry Editor Version 5.00") && txt.Contains(@"[HKEY_CURRENT_USER\" + GpuPref.SubKey + "]")
                    && txt.Contains("\"C:\\\\Test\\\\a.exe\"=\"GpuPreference=2;SwapEffectUpgradeEnable=1;\"") && txt.Contains("\"C:\\\\Test\\\\b.exe\"=-"),
                    "撤销文件:UTF-16、路径转义正确、原来有的写回原值、原来没有的写成删除(=-)");

                List<PrefChange> c3 = GpuPref.Apply(new string[] { A, B }, GpuPref.Default, "测试:恢复默认", out err);
                now = GpuPref.ReadAll();
                Check(c3.Count == 2 && now[A] == "SwapEffectUpgradeEnable=1;" && !now.ContainsKey(B), "恢复默认:去掉 GpuPreference、保留别的项;只剩它自己的条目直接删除");
                Check(GpuPref.Apply(new string[] { @"C:\Test\nope.exe" }, GpuPref.Default, "测试:没有的", out err).Count == 0, "对本来没有偏好的应用「恢复默认」:什么都不做");

                int n = GpuPref.Undo(c3, out err); now = GpuPref.ReadAll();
                Check(n == 2 && now[A] == "GpuPreference=1;SwapEffectUpgradeEnable=1;" && now[B] == "GpuPreference=1;", "撤销:回到「恢复默认」之前");
                n = GpuPref.Undo(c1, out err); now = GpuPref.ReadAll();
                Check(now[A] == "GpuPreference=2;SwapEffectUpgradeEnable=1;" && !now.ContainsKey(B), "再撤一步:回到最初(原来没有的条目被删掉)");

                // 用系统自带的 reg import 导入撤销文件:证明文件格式没问题,双击真的能还原
                GpuPref.Apply(new string[] { A, B }, GpuPref.Saving, "测试:改成节能", out err);
                now = GpuPref.ReadAll();
                Check(now[A] == "GpuPreference=1;SwapEffectUpgradeEnable=1;" && now[B] == "GpuPreference=1;", "(准备:状态已被改动,下面用撤销文件还原)");
                string undo2 = GpuPref.LastUndoFile;
                ProcessStartInfo psi = new ProcessStartInfo("reg.exe", "import \"" + undo2 + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                int code;
                using (Process p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(20000); code = p.ExitCode; }
                now = GpuPref.ReadAll();
                Check(code == 0 && now[A] == "GpuPreference=2;SwapEffectUpgradeEnable=1;" && !now.ContainsKey(B), "撤销文件:reg import 后恢复成改动之前(exit " + code + ")");

                // 含引号和反斜杠的名字:写入、撤销文件转义、导入都不出错
                List<PrefChange> cq = GpuPref.Apply(new string[] { Q }, GpuPref.Saving, "测试:特殊字符", out err);
                string undoQ = GpuPref.LastUndoFile;
                bool hadQ = GpuPref.ReadAll().ContainsKey(Q);
                psi = new ProcessStartInfo("reg.exe", "import \"" + undoQ + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(20000); code = p.ExitCode; }
                Check(cq.Count == 1 && hadQ && code == 0 && !GpuPref.ReadAll().ContainsKey(Q), "特殊字符(引号/反斜杠)的名字:写入、撤销文件转义、导入都正确");

                // 备份文件只留最近 60 份
                for (int i = 0; i < 65; i++) GpuPref.Apply(new string[] { @"C:\Test\loop" + i + ".exe" }, GpuPref.Saving, "测试:循环" + i, out err);
                Check(new DirectoryInfo(bak).GetFiles("*-撤销*.reg").Length <= 60, "撤销文件:超过 60 份自动清理旧的(现有 " + new DirectoryInfo(bak).GetFiles("*-撤销*.reg").Length + ")");
            }
            finally
            {
                GpuPref.SubKey = realSub; GpuPref.BackupDirOverride = realBak;
                try { Registry.CurrentUser.DeleteSubKeyTree(root, false); } catch { }
                try { Directory.Delete(bak, true); } catch { }
            }
            Check(GpuPref.SubKey == @"Software\Microsoft\DirectX\UserGpuPreferences", "自检结束后偏好键已还原成真实路径(没有残留测试改动)");

            // ---- 按应用汇总与状态(合成数据)----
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
            regs[@"C:\APPS\saved.exe"] = "GpuPreference=1;";      // 大小写不同也要对上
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
            Check(vsc != null && vsc.Count == 2 && vsc.DBytes == 150 * MB1 && vsc.IBytes == 10 * MB1 && vsc.Pref == 0 && vsc.Status.StartsWith("占独显 · 可切换"), "汇总:同一个程序的多个进程合并(Code.exe ×2:独显 150 MB、核显 10 MB)");
            Check(by("tiny.exe") == null, "汇总:运行中但只占 1 MB 的不列出");
            GpuRow ol = by("ollama.exe");
            Check(ol != null && ol.Keep && ol.Status.Contains("保留名单") && !GpuScanner.IsBatchCandidate(ol), "保留名单:ollama.exe 标记「在保留名单里」,一键全部不动");
            GpuRow gm = by("game.exe");
            Check(gm != null && gm.Keep && !GpuScanner.IsBatchCandidate(gm), "游戏名单:game.exe 一键全部不动");
            GpuRow dw = by("dwm.exe");
            Check(dw != null && dw.Critical && dw.Status.Contains("系统进程") && !GpuScanner.IsBatchCandidate(dw) && dw.CanSet, "系统进程:dwm.exe 一键全部不动,但手动选中仍可设置");
            GpuRow st = by("app.exe");
            Check(st != null && st.Store && !st.CanSet && st.Status.Contains("商店应用"), "商店应用(WindowsApps 路径):不乱写注册表,提示去 Windows 设置里改");
            GpuRow np = by("x.exe");
            Check(np != null && np.NoPath && !np.CanSet && np.Status.Contains("读不到路径"), "读不到路径的进程:不可设置并说明原因");
            GpuRow sv = by("saved.exe");
            Check(sv != null && sv.Pref == 1 && sv.Running && sv.Status.Contains("仍占独显") && sv.Status.Contains("重启"), "已设节能但还占独显(注册表路径大小写不同也能对上):提示重启该程序");
            GpuRow fn = by("fine.exe");
            Check(fn != null && fn.Pref == 1 && fn.Status.StartsWith("已生效") && fn.Status.Contains("核显"), "已设节能且已在核显上:显示「已生效 · 在核显上」");
            GpuRow lw = by("low.exe");
            Check(lw != null && lw.Pref == 1 && lw.Running && !lw.Status.StartsWith("已生效") && lw.Status.Contains("已很低"), "已设节能、独显占用本来就很小(2 MB)、核显上也没看到:不能说「已生效」,只说「独显占用已很低」");
            GpuRow hp = by("hp.exe");
            Check(hp != null && hp.Pref == 2 && hp.Status == "指定独显" && !GpuScanner.IsBatchCandidate(hp), "已设高性能:显示「指定独显」,一键全部不动");
            GpuRow idle = by("idle.exe");
            Check(idle != null && !idle.Running && idle.Pref == 1 && idle.Status.Contains("没在运行"), "注册表里有、但没在运行的程序也列出");
            GpuRow au = by("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");
            Check(au != null && au.CanSet && au.Pref == 1 && au.Path == "", "商店应用的 AUMID 键:可以设置");
            GpuRow zero = by("zero.exe");
            Check(zero != null && zero.Pref == 0 && zero.Raw == "GpuPreference=0;", "注册表里写着 GpuPreference=0 的:算系统默认");
            List<string> cand = new List<string>();
            foreach (GpuRow r in rows) if (GpuScanner.IsBatchCandidate(r)) cand.Add(r.Name);
            cand.Sort(StringComparer.Ordinal);
            Check(string.Join(",", cand.ToArray()) == "Code.exe,chrome.exe", "一键全部的候选恰好是 Code.exe、chrome.exe(实际:" + string.Join(",", cand.ToArray()) + ")");
            Check(rows.Count > 0 && rows[0].Name == "ollama.exe", "默认按独显显存从大到小排序");

            // 再来一轮:路径缓存应当按 PID+创建时间复用,换了创建时间要重新取
            GpuScanner sc2 = new GpuScanner();
            List<ProcRow> one = new List<ProcRow>(); one.Add(PR(900, "p.exe"));
            GpuSplit g2 = new GpuSplit(); g2.Dgpu[900] = 50 * MB1;
            // 不注入 PathOf:走真实的 ImagePath,不存在的 PID 返回空串 → 归入「读不到路径」,不抛异常
            List<GpuRow> r2 = sc2.Scan(one, g2, new Dictionary<string, string>(), keep, games);
            Check(r2.Count == 1 && r2[0].NoPath && r2[0].Status.Contains("读不到路径"), "不注入路径、进程不存在:归入「读不到路径」,不抛异常");
            // dwm.exe / csrss.exe:读不到路径(PID 不存在)时按 System32 兜底,并和注册表里的同一条合并成一行
            List<ProcRow> sysp = new List<ProcRow>(); sysp.Add(PR(901, "dwm.exe"));
            GpuSplit g3 = new GpuSplit(); g3.Dgpu[901] = 300 * MB1;
            Dictionary<string, string> sysRegs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string dwmPath = Path.Combine(Environment.SystemDirectory, "dwm.exe");
            sysRegs[dwmPath] = "GpuPreference=1;";
            List<GpuRow> r3 = new GpuScanner().Scan(sysp, g3, sysRegs, keep, games);
            Check(r3.Count == 1 && r3[0].Key.Equals(dwmPath, StringComparison.OrdinalIgnoreCase) && r3[0].CanSet && r3[0].Running && r3[0].Pref == 1,
                "没提权读不到 dwm.exe 路径时用 System32 兜底:能设置,且和注册表里的那条合并成一行(" + r3.Count + " 行)");

            // 配置往返:保留独显名单
            string savedDir = Config.Dir; Config savedCfg = Config.Cur;
            string tmpDir = Path.Combine(Path.GetTempPath(), "promus_selftest_gpu_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir); Config.Dir = tmpDir;
            try
            {
                Config c = new Config();
                Check(c.KeepGpuText.Contains("python.exe") && c.KeepGpuText.Contains("ollama.exe") && c.KeepGpuText.Contains("llama-server.exe"), "保留独显名单默认含 python / ollama / llama-server");
                c.KeepGpuText = "a.exe,b c.exe"; Config.Cur = c; c.Save(); Config.Load();
                Check(Config.Cur.KeepGpuText == "a.exe,b c.exe", "配置往返:保留独显名单");
                c.KeepGpuText = ""; c.Save(); Config.Load();
                Check(Config.Cur.KeepGpuText == "", "配置往返:名单清空后保持为空(不会被默认值覆盖回来)");
                File.WriteAllText(Config.FilePath, "closetotray=1\r\n", System.Text.Encoding.UTF8);      // 配置文件名跟着 exe 名走
                Config.Load();
                Check(Config.Cur.KeepGpuText.Contains("python.exe"), "配置兼容:旧 ini 没有 keepgpu 项时使用默认名单");
            }
            finally { Config.Dir = savedDir; Config.Cur = savedCfg; try { Directory.Delete(tmpDir, true); } catch { } }

            // 真实读一遍(只读):每进程显存按适配器拆分
            GpuSplit real = GpuSplit.Read();
            P("  真实读取:独显侧 " + real.Dgpu.Count + " 个进程,其余适配器侧 " + real.Other.Count + " 个进程");
            if (Gpu.Ok) Check(real.Dgpu.Count > 0, "真实读取:每进程显存拆分后独显侧有数据");
            Dictionary<string, string> realRegs = GpuPref.ReadAll();
            P("  真实偏好:" + realRegs.Count + " 条(只读)");
        }
    }
}
