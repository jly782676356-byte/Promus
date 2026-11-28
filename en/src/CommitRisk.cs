using System;
using System.IO;
using Microsoft.Win32;

namespace Promus
{
    // Commit charge risk calibration.
    // Looking only at "commit charge as a percentage of the limit" overstates the risk: when the page file is system-managed, the commit limit isn't fixed — near the top, the system grows the page file automatically.
    // So this also looks at: whether the page file is system-managed, how much of it is really used, how much disk space is left (how far it can still grow), and the growth rate over the last 3 minutes (how soon it hits the limit).
    internal static class CommitRisk
    {
        const ulong GB = 1073741824UL;
        static readonly object gate = new object();
        static bool pfAuto = true, pfAny = true;
        static string pfRoot = "C:\\";
        static DateTime cfgAt = DateTime.MinValue, diskAt = DateTime.MinValue;
        static ulong diskFree;

        // Page file configuration is read from the registry (no WMI, very cheap); free disk space is read every 30 seconds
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
                        bool thisAuto = path.StartsWith("?:") || rest.Length == 0 || rest.Replace(" ", "") == "00";   // "?:\pagefile.sys" or "C:\pagefile.sys 0 0" = system-managed
                        if (!thisAuto) auto = false;
                        pfRoot = path.StartsWith("?:") ? Path.GetPathRoot(Environment.SystemDirectory) : (Path.GetPathRoot(path) ?? pfRoot);
                    }
                pfAuto = pfAny && auto;
            }
            catch { pfAuto = false; }
        }

        // Evaluate after taking the latest system state
        public static void Evaluate(MemSnap s, double slopeGBMin)
        {
            if (Demo.On) { Apply(s, true, Demo.DiskFree, s.PagefileUsedPct, slopeGBMin); return; }     // Demo mode: don't read the real page file settings or free disk space
            Refresh();
            bool auto; ulong free;
            lock (gate) { auto = pfAny && pfAuto; free = diskFree; }
            Apply(s, auto, free, s.PagefileUsedPct, slopeGBMin);
        }

        // Pure function (easy to test): from the page file state and the growth rate, give the calibrated commit level and the time to exhaustion
        public static void Apply(MemSnap s, bool auto, ulong diskFreeBytes, double pfUsedPct, double slopeGBMin)
        {
            ulong alloc = s.CommitLimit > s.Total ? s.CommitLimit - s.Total : 0;
            s.PagefileAuto = auto; s.PagefileUsedPct = pfUsedPct; s.PagefileAlloc = alloc; s.DiskFree = diskFreeBytes;
            double headroom = s.CommitLimit > s.CommitTotal ? (s.CommitLimit - s.CommitTotal) / (double)GB : 0;

            // A system-managed page file can grow to about 3× physical memory (at least 4GB); it is also limited by free disk space (keeping 8GB spare)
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
            if (canExpand && lv >= 2) lv = 1;      // The page file can grow automatically and little of it is actually used: a high percentage is not a risk

            s.CommitSlopeGBMin = slopeGBMin;
            s.CommitEtaMin = -1; s.CommitEtaExpMin = -1;
            if (slopeGBMin >= 0.05)
            {
                double eta = headroom / slopeGBMin;
                double etaExp = (headroom + expand / (double)GB) / slopeGBMin;
                s.CommitEtaMin = eta; s.CommitEtaExpMin = etaExp;
                if (canExpand)
                {
                    // It can grow: only "hits the limit soon even after growing" counts as a risk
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
