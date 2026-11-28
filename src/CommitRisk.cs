using System;
using System.IO;
using Microsoft.Win32;

namespace Promus
{
    // 提交量风险校准。
    // 光看"提交量占上限的百分比"会虚报:页面文件由系统管理时,提交上限不是固定的 —— 快到顶时系统会自动扩容页面文件。
    // 所以这里同时看:页面文件是不是系统管理、实际用了多少、磁盘还剩多少(决定还能扩多少)、近 3 分钟的增速(决定多久到顶)。
    internal static class CommitRisk
    {
        const ulong GB = 1073741824UL;
        static readonly object gate = new object();
        static bool pfAuto = true, pfAny = true;
        static string pfRoot = "C:\\";
        static DateTime cfgAt = DateTime.MinValue, diskAt = DateTime.MinValue;
        static ulong diskFree;

        // 页面文件配置读注册表(不走 WMI,开销很小);磁盘剩余每 30 秒读一次
        static void Refresh()
        {
            DateTime now = DateTime.UtcNow;
            lock (gate)
            {
                if ((now - cfgAt).TotalMinutes >= 10) { ReadConfig(); cfgAt = now; diskAt = DateTime.MinValue; }
                if ((now - diskAt).TotalSeconds >= 30)
                {
                    try { diskFree = (ulong)new DriveInfo(pfRoot).AvailableFreeSpace; } catch { diskFree = 0; }
                    diskAt = now;
                }
            }
        }

        static void ReadConfig()
        {
            try
            {
                string[] v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "PagingFiles", null) as string[];
                pfAny = false; bool auto = true;
                if (v != null)
                    foreach (string e in v)
                    {
                        string s = (e ?? "").Trim();
                        if (s.Length == 0) continue;
                        pfAny = true;
                        int sp = s.IndexOf(' ');
                        string path = sp < 0 ? s : s.Substring(0, sp);
                        string rest = sp < 0 ? "" : s.Substring(sp + 1).Trim();
                        bool thisAuto = path.StartsWith("?:") || rest.Length == 0 || rest.Replace(" ", "") == "00";   // "?:\pagefile.sys" 或 "C:\pagefile.sys 0 0" = 系统管理
                        if (!thisAuto) auto = false;
                        pfRoot = path.StartsWith("?:") ? Path.GetPathRoot(Environment.SystemDirectory) : (Path.GetPathRoot(path) ?? pfRoot);
                    }
                pfAuto = pfAny && auto;
            }
            catch { pfAuto = false; }
        }

        // 取最新的系统状态后评估
        public static void Evaluate(MemSnap s, double slopeGBMin)
        {
            if (Demo.On) { Apply(s, true, Demo.DiskFree, s.PagefileUsedPct, slopeGBMin); return; }     // 演示模式:不读真实的页面文件设置和磁盘剩余
            Refresh();
            bool auto; ulong free;
            lock (gate) { auto = pfAny && pfAuto; free = diskFree; }
            Apply(s, auto, free, s.PagefileUsedPct, slopeGBMin);
        }

        // 纯函数(便于测试):根据页面文件状态与增速,给出校准后的提交量等级和耗尽时间
        public static void Apply(MemSnap s, bool auto, ulong diskFreeBytes, double pfUsedPct, double slopeGBMin)
        {
            ulong alloc = s.CommitLimit > s.Total ? s.CommitLimit - s.Total : 0;
            s.PagefileAuto = auto; s.PagefileUsedPct = pfUsedPct; s.PagefileAlloc = alloc; s.DiskFree = diskFreeBytes;
            double headroom = s.CommitLimit > s.CommitTotal ? (s.CommitLimit - s.CommitTotal) / (double)GB : 0;

            // 系统管理的页面文件最大约为 物理内存的 3 倍(至少 4GB);实际还受磁盘剩余空间限制(留 8GB 余地)
            ulong expand = 0;
            if (auto)
            {
                ulong maxTotal = Math.Max(3UL * s.Total, 4UL * GB);
                ulong room = maxTotal > alloc ? maxTotal - alloc : 0;
                ulong disk = diskFreeBytes > 8UL * GB ? diskFreeBytes - 8UL * GB : 0;
                expand = Math.Min(room, disk);
            }
            s.ExpandBytes = expand;

            double pct = s.CommitPct;
            int lv = pct >= 90 ? 3 : (pct >= 80 ? 2 : (pct >= 70 ? 1 : 0));
            bool canExpand = auto && expand >= 16UL * GB && pfUsedPct < 50;
            if (canExpand && lv >= 2) lv = 1;      // 页面文件可自动扩容且实际没用多少:百分比高不构成风险

            s.CommitSlopeGBMin = slopeGBMin;
            s.CommitEtaMin = -1; s.CommitEtaExpMin = -1;
            if (slopeGBMin >= 0.05)
            {
                double eta = headroom / slopeGBMin;
                double etaExp = (headroom + expand / (double)GB) / slopeGBMin;
                s.CommitEtaMin = eta; s.CommitEtaExpMin = etaExp;
                if (canExpand)
                {
                    // 能扩容:只有"连扩容之后也很快到顶"才算风险
                    if (etaExp < 10) lv = Math.Max(lv, 3);
                    else if (etaExp < 30) lv = Math.Max(lv, 2);
                    else if (eta < 5) lv = Math.Max(lv, 1);
                }
                else
                {
                    if (eta < 10) lv = Math.Max(lv, 3);
                    else if (eta < 30) lv = Math.Max(lv, 2);
                    else if (eta < 90) lv = Math.Max(lv, 1);
                }
            }
            if (pct >= 98 && !canExpand) lv = 3;
            s.CommitLevelAdj = lv;
        }
    }
}
