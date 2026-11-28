using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Promus
{
    internal sealed partial class MainForm
    {
        bool syncing;

        static T At<T>(Control parent, T c, int x, int y) where T : Control
        {
            c.Location = new Point(S(x), S(y)); parent.Controls.Add(c); return c;
        }

        static Label Lb(Control parent, string text, int x, int y, Font f, Color col)
        {
            Label l = Ui.L(text, f, col, parent.BackColor);
            l.Location = new Point(S(x), S(y)); parent.Controls.Add(l); return l;
        }

        void NumHook(NumericUpDown n, Action<int> set)
        {
            n.ValueChanged += delegate { if (syncing) return; set((int)n.Value); Config.Cur.Save(); };
        }

        static Section Sec(string title)
        {
            Section s = new Section(); s.Title = title; s.Dock = DockStyle.Fill; return s;
        }

        // 列表卡片筛选行尾的计数文字:行里放得下就靠右放在行尾;窗口窄、放不下时挪到筛选行下面单独一行,列表跟着下移,不再压住输入框和按钮
        static void PlaceCount(Control sec, Label count, Control rowEnd, Control list)
        {
            int x = sec.Width - S(14) - count.Width;
            bool inRow = x >= rowEnd.Right + S(12);
            count.Location = inRow ? new Point(x, S(40)) : new Point(Math.Max(S(14), x), S(70));
            int top = inRow ? S(70) : S(92);
            Rectangle r = new Rectangle(S(2), top, sec.Width - S(4), Math.Max(S(40), sec.Height - top - S(2)));
            if (list.Bounds != r) list.Bounds = r;
        }

        // ============================ 进程页 ============================
        DarkList lvProc;
        TextBox txtFilter;
        NumericUpDown nudMin;
        InkCheck chkLeak;
        Label lblCount;
        Label lblName, lblPath, lblStats, lblFlags, lblMsg;
        DarkCombo cmbMem, cmbPri, cmbEco, cmbWsKind, cmbIo, cmbAff;
        InkButton btnSnap;
        InkCheck chkWs;
        NumericUpDown nudWs;
        InkButton btnApply, btnTrim, btnDemote, btnRestore, btnRule, btnProtect, btnKill;
        ProcRow selRow;
        long procStampSeen = -1;
        readonly Dictionary<int, ListViewItem> procItems = new Dictionary<int, ListViewItem>();
        readonly ProcSorter procSorter = new ProcSorter();

        sealed class ProcSorter : IComparer
        {
            public int Col = 2; public bool Asc;
            static int Rank(ProcRow r) { return (r.Leak ? 16 : 0) + (r.HandleLeak ? 8 : 0) + (r.Foreground ? 4 : 0) + (r.HasRule ? 2 : 0) + (r.Protected ? 1 : 0); }
            public int Compare(object a, object b)
            {
                ProcRow x = (ProcRow)((ListViewItem)a).Tag, y = (ProcRow)((ListViewItem)b).Tag;
                int r;
                switch (Col)
                {
                    case 0: r = string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase); break;
                    case 1: r = x.Pid.CompareTo(y.Pid); break;
                    case 2: r = x.WS.CompareTo(y.WS); break;
                    case 3: r = x.PrivWS.CompareTo(y.PrivWS); break;
                    case 4: r = x.Commit.CompareTo(y.Commit); break;
                    case 5: r = x.LeakSlope.CompareTo(y.LeakSlope); break;
                    case 6: r = x.PfPerSec.CompareTo(y.PfPerSec); break;
                    case 7: r = x.CpuPct.CompareTo(y.CpuPct); break;
                    case 8: r = x.Handles.CompareTo(y.Handles); break;
                    case 9: r = x.HandleSlope.CompareTo(y.HandleSlope); break;
                    case 10: r = x.VramBytes.CompareTo(y.VramBytes); break;
                    default: r = Rank(x).CompareTo(Rank(y)); break;
                }
                if (r == 0) r = x.Pid.CompareTo(y.Pid);
                return Asc ? r : -r;
            }
        }

        Panel BuildProcessPage()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg;
            TableLayoutPanel tl = new TableLayoutPanel();
            tl.Dock = DockStyle.Fill; tl.ColumnCount = 2; tl.RowCount = 1; tl.BackColor = Theme.Bg;
            tl.Padding = new Padding(S(16), S(10), S(16), S(12));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(356)));
            page.Controls.Add(tl);

            // ---- 左:筛选 + 列表 ----
            Section left = Sec("PROCESSES|点列头排序 · 名字前的小杯 = 占物理内存的比例 · 内存单位 MB"); left.Margin = new Padding(0, 0, S(12), 0);
            tl.Controls.Add(left, 0, 0);
            Lb(left, "搜索", 14, 40, Theme.Small, Theme.Dim);
            txtFilter = At(left, Ui.Txt(170), 50, 36);
            Label lblMinWs = Lb(left, "工作集 ≥", 238, 40, Theme.Small, Theme.Dim);
            nudMin = At(left, Ui.Num(0, 65536, 20, 66), 296, 36);
            Label lblMinMB = Lb(left, "MB", 366, 40, Theme.Small, Theme.Dim);
            chkLeak = At(left, Ui.Chk("只看疑似泄漏", Theme.Bg), 406, 37);
            btnSnap = At(left, Ui.Btn("快照对比…", false, 92, 28), 530, 35);
            lblCount = Lb(left, "", 0, 40, Theme.Small, Theme.Dim);

            lvProc = new DarkList();
            string[] cols = { "进程名", "PID", "工作集", "私有", "提交", "增长/分", "缺页/秒", "CPU%", "句柄", "句柄/分", "显存", "状态" };
            int[] widths = { 138, 50, 62, 56, 60, 58, 60, 44, 54, 54, 56, 120 };
            for (int i = 0; i < cols.Length; i++)
            {
                ColumnHeader h = new ColumnHeader();
                h.Text = cols[i]; h.Width = S(widths[i]);
                if (i >= 1 && i <= 10) h.TextAlign = HorizontalAlignment.Right;
                lvProc.Columns.Add(h);
            }
            lvProc.SortCol = 2; lvProc.SortAsc = false; procSorter.Col = 2; procSorter.Asc = false;
            lvProc.ListViewItemSorter = procSorter;
            lvProc.ShareOf = delegate(ListViewItem it)
            {
                ProcRow r = it.Tag as ProcRow; MemSnap m = Sampler.I.Latest;
                if (r == null || m == null || m.Total == 0) return 0;
                return Math.Min(1.0, Math.Sqrt((double)r.WS / m.Total * 4.0));   // 开方刻度:小进程也看得见
            };
            left.Controls.Add(lvProc);
            left.Resize += delegate
            {
                // 窗口窄时搜索框从 170 缩到最少 100,后面的控件跟着左移,「快照对比…」不伸出卡片
                int tw = Math.Max(S(100), Math.Min(S(170), left.Width - S(466))), dx = tw - S(170);
                txtFilter.Width = tw;
                lblMinWs.Left = S(238) + dx; nudMin.Left = S(296) + dx; lblMinMB.Left = S(366) + dx;
                chkLeak.Left = S(406) + dx; btnSnap.Left = S(530) + dx;
                PlaceCount(left, lblCount, btnSnap, lvProc);
            };
            lvProc.ColumnClick += delegate(object s, ColumnClickEventArgs e)
            {
                if (lvProc.SortCol == e.Column) lvProc.SortAsc = !lvProc.SortAsc;
                else { lvProc.SortCol = e.Column; lvProc.SortAsc = e.Column == 0; }
                procSorter.Col = lvProc.SortCol; procSorter.Asc = lvProc.SortAsc;
                lvProc.Sort(); lvProc.Invalidate();
            };
            lvProc.SelectedIndexChanged += delegate { OnProcSelect(); };
            txtFilter.TextChanged += delegate { UpdateProcPage(true); };
            nudMin.ValueChanged += delegate { UpdateProcPage(true); };
            chkLeak.CheckedChanged += delegate { UpdateProcPage(true); };
            btnSnap.Click += delegate { OpenSnapshot(); };

            // ---- 右:资源分配 ----
            Section d = Sec("ALLOCATE|资源分配"); d.Margin = new Padding(0);
            tl.Controls.Add(d, 1, 0);
            lblName = Lb(d, "请在左侧选择一个进程", 14, 36, Theme.Bold, Theme.Main);
            lblPath = Lb(d, "", 14, 62, Theme.Small, Theme.Dim);
            lblPath.AutoSize = false; lblPath.Size = new Size(S(322), S(32)); lblPath.AutoEllipsis = true;
            lblStats = Lb(d, "", 14, 98, Theme.Small, Theme.Main);
            lblStats.AutoSize = false; lblStats.Size = new Size(S(322), S(34));
            lblFlags = Lb(d, "", 14, 136, Theme.Small, Theme.Dim);
            lblFlags.AutoSize = false; lblFlags.Size = new Size(S(322), S(18));

            Lb(d, "内存优先级", 14, 170, Theme.Base, Theme.Main);
            cmbMem = At(d, Ui.Combo(ProcCtl.MemPrioNames, 192), 122, 166);
            Lb(d, "CPU 优先级", 14, 200, Theme.Base, Theme.Main);
            cmbPri = At(d, Ui.Combo(ProcCtl.PriNames, 192), 122, 196); cmbPri.SelectedIndex = 2;
            Lb(d, "效率模式", 14, 230, Theme.Base, Theme.Main);
            cmbEco = At(d, Ui.Combo(ProcCtl.EcoNames, 192), 122, 226);
            Lb(d, "I/O 优先级", 14, 260, Theme.Base, Theme.Main);
            cmbIo = At(d, Ui.Combo(ProcCtl.IoNames, 192), 122, 256); cmbIo.SelectedIndex = 2;
            Lb(d, "CPU 范围", 14, 290, Theme.Base, Theme.Main);
            string[] affItems = new string[5]; Array.Copy(ProcCtl.AffLabels(), affItems, 4); affItems[4] = "自定义(不改)";
            cmbAff = At(d, Ui.Combo(affItems, 192), 122, 286);
            chkWs = At(d, Ui.Chk("限制工作集上限", Theme.Bg), 14, 322);
            nudWs = At(d, Ui.Num(16, 262144, 1024, 84), 122, 350);
            Lb(d, "MB", 212, 354, Theme.Small, Theme.Dim);
            cmbWsKind = At(d, Ui.Combo(new string[] { "软上限(推荐)", "硬上限(危险)" }, 106), 236, 350);

            btnApply = At(d, Ui.Btn("应用设置", true, 156, 32), 14, 394);
            btnTrim = At(d, Ui.Btn("立即修剪", false, 156, 32), 178, 394);
            btnDemote = At(d, Ui.Btn("降级为后台", false, 156, 32), 14, 432);
            btnRestore = At(d, Ui.Btn("恢复默认", false, 156, 32), 178, 432);
            btnRule = At(d, Ui.Btn("保存为规则", false, 156, 32), 14, 470);
            btnProtect = At(d, Ui.Btn("加入保护名单", false, 156, 32), 178, 470);
            btnKill = At(d, Ui.Btn("结束进程", false, 320, 32), 14, 508); btnKill.Danger = true;
            lblMsg = Lb(d, "", 14, 552, Theme.Small, Theme.Dim);
            lblMsg.AutoSize = false; lblMsg.Size = new Size(S(322), S(56));

            btnApply.Click += delegate { DoApply(); };
            btnTrim.Click += delegate { DoTrim(); };
            btnDemote.Click += delegate { DoOnSelected("降级", delegate(ProcRow r) { return ProcCtl.Demote(r.Pid); }); };
            btnRestore.Click += delegate { DoOnSelected("恢复默认", delegate(ProcRow r) { return ProcCtl.Restore(r.Pid); }); LoadDetail(true); };
            btnRule.Click += delegate { DoSaveRule(); };
            btnProtect.Click += delegate { DoProtect(); };
            btnKill.Click += delegate { DoKill(); };
            SetDetailEnabled(false);
            return page;
        }

        void SetDetailEnabled(bool on)
        {
            Control[] cs = { cmbMem, cmbPri, cmbEco, cmbIo, cmbAff, chkWs, nudWs, cmbWsKind, btnApply, btnTrim, btnDemote, btnRestore, btnRule, btnProtect, btnKill };
            foreach (Control c in cs) c.Enabled = on;
        }

        static string StatusText(ProcRow r)
        {
            List<string> p = new List<string>();
            if (r.Foreground) p.Add("前台");
            if (r.Leak) p.Add("疑似泄漏");
            if (r.HandleLeak) p.Add("句柄泄漏"); else if (r.HandleHog) p.Add("句柄过多");
            if (r.BusySecs >= 300 && !r.Foreground) p.Add("满核" + Watch.Dur(r.BusySecs));
            if (r.Delta60 >= 512L * 1048576L) p.Add("60秒" + Fmt.Signed(r.Delta60));
            if (r.Name == "Memory Compression") p.Add("压缩存储");
            else if (Protect.IsCritical(r.Name)) p.Add("系统关键");
            else if (r.Protected) p.Add("已保护");
            else if (r.UiSensitive) p.Add("界面敏感");
            if (r.IsGame) p.Add("游戏");
            if (r.HasRule) p.Add("规则");
            if (r.IdleSecs >= 60) p.Add("空闲" + (r.IdleSecs >= 3600 ? ((int)(r.IdleSecs / 3600)) + "时" : ((int)(r.IdleSecs / 60)) + "分"));
            return string.Join(" · ", p.ToArray());
        }

        void FillProcItem(ListViewItem it, ProcRow r)
        {
            bool dimName = r.Protected || Protect.IsCritical(r.Name);
            DarkList.SetCell(it, 0, r.Name, dimName ? Theme.Dim : Theme.Main);
            DarkList.SetCell(it, 1, r.Pid.ToString(), Theme.Dim);
            DarkList.SetCell(it, 2, Fmt.Mb(r.WS), Theme.Main);
            DarkList.SetCell(it, 3, Fmt.Mb(r.PrivWS), Theme.Main);
            DarkList.SetCell(it, 4, Fmt.Mb(r.Commit), Theme.Main);
            bool growing = Math.Abs(r.LeakSlope) >= 0.1;
            DarkList.SetCell(it, 5, growing ? r.LeakSlope.ToString("+0.0;-0.0") : "—", r.Leak ? Theme.Bad : (r.LeakSlope >= 1 ? Theme.Warn : Theme.Dim));
            DarkList.SetCell(it, 6, r.PfPerSec >= 1 ? r.PfPerSec.ToString("N0") : "0", r.PfPerSec > 5000 ? Theme.Warn : Theme.Dim);
            DarkList.SetCell(it, 7, r.CpuPct >= 0.05 ? r.CpuPct.ToString("0.0") : "0", r.CpuPct >= 25 ? Theme.Warn : Theme.Dim);
            DarkList.SetCell(it, 8, r.Handles.ToString("N0"), r.HandleLeak ? Theme.Bad : (r.HandleHog || r.Handles > 20000 ? Theme.Warn : Theme.Dim));
            DarkList.SetCell(it, 9, Math.Abs(r.HandleSlope) >= 1 ? r.HandleSlope.ToString("+0;-0") : "—", r.HandleLeak ? Theme.Bad : Theme.Dim);
            // 系统的"GPU 进程显存"计数器会把共享画面算进每个打开它的进程(桌面合成器 dwm 尤其明显),可能超过显卡总量:封顶并加 + 号
            MemSnap vm = Sampler.I.Latest; ulong vtot = vm == null ? 0 : vm.VramTotal;
            string vtxt = r.VramBytes == 0 ? "—" : (vtot > 0 && r.VramBytes > vtot ? Fmt.Mb(vtot) + "+" : Fmt.Mb(r.VramBytes));
            DarkList.SetCell(it, 10, vtxt, r.VramBytes > 0 ? Theme.Main : Theme.Dim);
            DarkList.SetCell(it, 11, StatusText(r), r.Leak || r.HandleLeak ? Theme.Bad : (r.Foreground ? Theme.Main : Theme.Dim));
        }

        void UpdateProcPage(bool force)
        {
            long st = Sampler.I.ProcStamp;
            if (!force && st == procStampSeen) return;
            procStampSeen = st;
            List<ProcRow> rows = Sampler.I.Procs;
            string filter = txtFilter.Text.Trim().ToLowerInvariant();
            ulong minB = (ulong)nudMin.Value * 1048576UL;
            bool leakOnly = chkLeak.Checked;
            int fgPid = Sampler.I.Fg.Pid;
            HashSet<int> keep = new HashSet<int>();
            int shown = 0, leaks = 0;
            lvProc.BeginUpdate();
            foreach (ProcRow r in rows)
            {
                r.Foreground = r.Pid == fgPid;
                if (r.Leak) leaks++;
                if (r.WS < minB) continue;
                if (leakOnly && !r.Leak) continue;
                if (filter.Length > 0 && r.Name.ToLowerInvariant().IndexOf(filter) < 0 && r.Pid.ToString().IndexOf(filter) < 0) continue;
                keep.Add(r.Pid); shown++;
                ListViewItem it;
                if (!procItems.TryGetValue(r.Pid, out it) || ((ProcRow)it.Tag).CreateTime != r.CreateTime)
                {
                    if (it != null) lvProc.Items.Remove(it);
                    it = new ListViewItem(r.Name);
                    it.UseItemStyleForSubItems = false;
                    it.Tag = r;
                    procItems[r.Pid] = it;
                    lvProc.Items.Add(it);
                }
                it.Tag = r;
                FillProcItem(it, r);
            }
            List<int> stale = new List<int>();
            foreach (int pid in procItems.Keys) if (!keep.Contains(pid)) stale.Add(pid);
            foreach (int pid in stale) { lvProc.Items.Remove(procItems[pid]); procItems.Remove(pid); }
            lvProc.Sort();
            lvProc.EndUpdate();
            lvProc.Sync();
            lblCount.Text = shown + " / " + rows.Count + " 个进程" + (leaks > 0 ? " · 疑似泄漏 " + leaks : "");
            PlaceCount(lblCount.Parent, lblCount, btnSnap, lvProc);

            if (lvProc.SelectedItems.Count > 0) { selRow = (ProcRow)lvProc.SelectedItems[0].Tag; LoadDetail(false); }
        }
        void OnProcSelect()
        {
            if (lvProc.SelectedItems.Count == 0) { selRow = null; lblName.Text = "请在左侧选择一个进程"; lblPath.Text = ""; lblStats.Text = ""; lblFlags.Text = ""; SetDetailEnabled(false); return; }
            selRow = (ProcRow)lvProc.SelectedItems[0].Tag;
            lblMsg.Text = "";
            LoadDetail(true);
        }

        void LoadDetail(bool full)
        {
            ProcRow r = selRow;
            if (r == null) return;
            lblName.Text = r.Name + "  ·  PID " + r.Pid;
            lblStats.Text = "工作集 " + Fmt.Bytes(r.WS) + "(私有 " + Fmt.Bytes(r.PrivWS) + ")  ·  提交 " + Fmt.Bytes(r.Commit) + "\n峰值 " + Fmt.Bytes(r.PeakWS)
                + "  ·  线程 " + r.Threads + "  ·  句柄 " + r.Handles.ToString("N0") + (r.VramBytes > 0 ? "  ·  显存 " + Fmt.Bytes(r.VramBytes) : "");
            lblFlags.Text = StatusText(r);
            if (!full) return;
            bool critical = Protect.IsCritical(r.Name);
            SetDetailEnabled(!critical);
            lblPath.Text = ProcCtl.ImagePath(r.Pid);
            if (critical) { lblMsg.Text = "这是内核/安全关键进程,为避免系统不稳定,禁止修改和结束。"; return; }
            int mem = ProcCtl.GetMemPrio(r.Pid);
            cmbMem.SelectedIndex = (mem >= 1 && mem <= 5) ? 5 - mem : 0;
            int pri = ProcCtl.GetPriIndex(r.Pid);
            cmbPri.SelectedIndex = pri >= 0 ? pri : 2;
            int eco = ProcCtl.GetEco(r.Pid);
            cmbEco.SelectedIndex = eco >= 0 ? eco : 0;
            int io = ProcCtl.GetIoPrio(r.Pid);
            cmbIo.SelectedIndex = io >= 0 && io <= 2 ? io : 2;
            int af = ProcCtl.GetAffPreset(r.Pid);
            cmbAff.SelectedIndex = af >= 0 ? af : 4;
            ulong mn, mx; uint fl;
            if (ProcCtl.GetWsLimit(r.Pid, out mn, out mx, out fl) && (mx > (4UL << 20) || (fl & 0x5) != 0))
            {
                chkWs.Checked = true;
                nudWs.Value = Math.Max(nudWs.Minimum, Math.Min(nudWs.Maximum, (decimal)(mx >> 20)));
                cmbWsKind.SelectedIndex = (fl & 0x4) != 0 ? 1 : 0;
            }
            else chkWs.Checked = false;
        }

        void Say(string s) { lblMsg.Text = s; SetStatus(s); Log.Info(s); }

        void DoOnSelected(string what, Func<ProcRow, string> act)
        {
            ProcRow r = selRow; if (r == null) return;
            string res = act(r);
            Say(what + " " + r.Name + " #" + r.Pid + ":" + res);
        }

        void DoApply()
        {
            ProcRow r = selRow; if (r == null) return;
            StringBuilder sb = new StringBuilder(); string e;
            int mem = 5 - cmbMem.SelectedIndex;
            sb.Append(ProcCtl.SetMemPrio(r.Pid, mem, out e) ? "内存优先级→" + mem + " " : "内存优先级失败(" + e + ") ");
            sb.Append(ProcCtl.SetPriIndex(r.Pid, cmbPri.SelectedIndex, out e) ? "CPU优先级→" + ProcCtl.PriNames[cmbPri.SelectedIndex] + " " : "CPU优先级失败(" + e + ") ");
            sb.Append(ProcCtl.SetEco(r.Pid, cmbEco.SelectedIndex, out e) ? "效率模式→" + ProcCtl.EcoNames[cmbEco.SelectedIndex] + " " : "效率模式失败(" + e + ") ");
            sb.Append(ProcCtl.SetIoPrio(r.Pid, cmbIo.SelectedIndex, out e) ? "I/O优先级→" + ProcCtl.IoNames[cmbIo.SelectedIndex] + " " : "I/O优先级失败(" + e + ") ");
            if (cmbAff.SelectedIndex <= 3)
                sb.Append(ProcCtl.SetAffinity(r.Pid, cmbAff.SelectedIndex, out e) ? "CPU范围→" + ProcCtl.AffLabels()[cmbAff.SelectedIndex] + " " : "CPU范围失败(" + e + ") ");
            if (chkWs.Checked)
            {
                bool hard = cmbWsKind.SelectedIndex == 1;
                if (hard && MessageBox.Show(this, "硬上限会强制把该进程的物理内存限制在 " + nudWs.Value + " MB,超出的页被换出。\n如果它确实需要更多内存,会出现剧烈换页和卡顿。\n\n确定使用硬上限吗?", "硬上限确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { sb.Append("(已取消硬上限)"); }
                else sb.Append(ProcCtl.SetWsMax(r.Pid, (ulong)nudWs.Value * 1048576UL, hard, out e) ? "工作集" + (hard ? "硬" : "软") + "上限→" + nudWs.Value + "MB " : "工作集上限失败(" + e + ") ");
            }
            else
            {
                ulong mn, mx; uint fl;
                if (ProcCtl.GetWsLimit(r.Pid, out mn, out mx, out fl) && (mx > (4UL << 20) || (fl & 0x5) != 0))
                    sb.Append(ProcCtl.ClearWsLimit(r.Pid, out e) ? "已取消工作集上限 " : "取消上限失败(" + e + ") ");
            }
            Say("应用 " + r.Name + " #" + r.Pid + ":" + sb.ToString().TrimEnd());
        }

        void DoTrim()
        {
            ProcRow r = selRow; if (r == null) return;
            long f = ProcCtl.Trim(r.Pid);
            Say(f >= 0 ? "已修剪 " + r.Name + " #" + r.Pid + ",工作集下降约 " + Fmt.Bytes((ulong)f) : "修剪 " + r.Name + " 失败(权限不足?)");
        }

        void DoSaveRule()
        {
            ProcRow r = selRow; if (r == null) return;
            ProcRule rule = new ProcRule();
            rule.Name = r.Name;
            int mem = 5 - cmbMem.SelectedIndex; rule.MemPrio = mem == 5 ? 0 : mem;
            rule.PriClass = cmbPri.SelectedIndex == 2 ? 0 : cmbPri.SelectedIndex + 1;
            rule.Eco = cmbEco.SelectedIndex == 0 ? 0 : cmbEco.SelectedIndex;
            if (chkWs.Checked) { rule.WsMaxMB = (int)nudWs.Value; rule.WsHard = cmbWsKind.SelectedIndex == 1; }
            rule.IoPrio = cmbIo.SelectedIndex == 2 ? 0 : cmbIo.SelectedIndex + 1;                      // 默认"正常"视为不改
            rule.Affinity = (cmbAff.SelectedIndex == 0 || cmbAff.SelectedIndex == 4) ? 0 : cmbAff.SelectedIndex + 1;   // 默认"全部"/自定义视为不改
            if (rule.MemPrio == 0 && rule.PriClass == 0 && rule.Eco == 0 && rule.WsMaxMB == 0 && rule.IoPrio == 0 && rule.Affinity == 0)
            {
                Say("当前各项都是默认值,没有可保存的规则。先在上面调整想固定的设置,再点「保存为规则」。");
                return;
            }
            if (rule.WsHard && !ConfirmHardRule(rule.Name, rule.WsMaxMB)) return;
            lock (Config.Cur.Gate)
            {
                Config.Cur.Rules.RemoveAll(delegate(ProcRule x) { return string.Equals(x.Name, rule.Name, StringComparison.OrdinalIgnoreCase); });
                Config.Cur.Rules.Add(rule);
            }
            Config.Cur.Save();
            RefreshRulesList();
            Say("已保存规则:以后每次 " + r.Name + " 启动都会自动套用这些设置(可在「设置 → 规则与名单」里修改)。");
        }

        void DoProtect()
        {
            ProcRow r = selRow; if (r == null) return;
            List<string> l = Config.SplitNames(Config.Cur.ProtectText);
            if (!l.Contains(r.Name)) l.Add(r.Name);
            Config.Cur.ProtectText = string.Join("\r\n", l.ToArray());
            Config.Cur.RebuildSets(); Config.Cur.Save();
            if (txtProtect != null) txtProtect.Text = Config.Cur.ProtectText;
            Say(r.Name + " 已加入保护名单:自动清理和规则不会再修剪它。");
        }

        void DoKill()
        {
            ProcRow r = selRow; if (r == null) return;
            // 不在当前登录会话里的(系统服务、别的用户的程序)多提醒一句:管理员下能结束它们,有的结束后 Windows 会重启
            string extra = r.Session != Sys.SessionId
                ? "\n\n注意:它不在你当前的登录会话里(系统服务或别的用户的程序)。结束系统服务可能让网络、声音、打印等功能失灵;有的(例如承载 RPC / DCOM 的 svchost.exe)会让 Windows 重启。"
                : "";
            if (MessageBox.Show(this, "确定要结束进程 " + r.Name + "(PID " + r.Pid + ")吗?\n\n该进程中未保存的数据会丢失。" + extra, "结束进程",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            string e;
            if (ProcCtl.Kill(r.Pid, r.CreateTime, out e)) Say("已结束 " + r.Name + " #" + r.Pid);
            else Say("结束 " + r.Name + " 失败:" + e);
            Sampler.I.Poke();
        }

        // ============================ 清理页 ============================
        InkCheck[] chkOps;
        InkButton btnRunSel;
        DarkList lvRes;
        Label lblOps, lblAutoStatus;
        Section resCard;
        string resTitle = "RESULT|最近一次清理结果";
        InkCheck chkAuto, chkGuard, chkNotify;
        NumericUpDown nudAvail, nudCommit, nudHold, nudCool, nudTrimMin, nudBudget;
        DarkCombo cmbProfile;

        Panel BuildCleanPage()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg;
            page.AutoScroll = true; Ui.ScrollTheme(page);
            TableLayoutPanel tl = new TableLayoutPanel();
            tl.ColumnCount = 2; tl.RowCount = 1; tl.BackColor = Theme.Bg;
            tl.Padding = new Padding(S(16), S(10), S(16), S(12));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
            page.Controls.Add(tl);
            // 窗口矮时(默认的 1200×800 就不够)整页上下滚,而不是把「上次清理的结果」压扁、切掉一半:
            // 内容至少要 上边距 + 操作卡 428 + 间隔 + 结果卡 268(表 188 + 两行说明)+ 下边距
            int cleanMinH = S(10) + S(428) + S(12) + S(268) + S(12);
            page.Resize += delegate
            {
                if (page.Width < 10) return;
                bool scroll = page.Height < cleanMinH;
                page.AutoScrollMinSize = new Size(0, scroll ? cleanMinH : 0);
                tl.SetBounds(0, page.AutoScrollPosition.Y, page.Width - (scroll ? SystemInformation.VerticalScrollBarWidth : 0), scroll ? cleanMinH : page.Height);
            };

            TableLayoutPanel lc = new TableLayoutPanel();
            lc.Dock = DockStyle.Fill; lc.ColumnCount = 1; lc.RowCount = 2; lc.BackColor = Theme.Bg; lc.Margin = new Padding(0, 0, S(12), 0);
            lc.RowStyles.Add(new RowStyle(SizeType.Absolute, S(428)));
            lc.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tl.Controls.Add(lc, 0, 0);

            // ---- 操作卡 ----
            Section ops = Sec("ACTIONS|按代价从低到高;执行顺序:先修剪 → 再写回 → 最后丢缓存"); ops.Margin = new Padding(0, 0, 0, S(12));
            lc.Controls.Add(ops, 0, 0);
            CleanOp[] all = { CleanOp.TrimBackground, CleanOp.StandbyLow, CleanOp.FileCache, CleanOp.ModifiedList, CleanOp.StandbyAll, CleanOp.EmptyAll };
            chkOps = new InkCheck[6];
            RiskTag[] risks = new RiskTag[6]; Label[] descs = new Label[6];
            for (int i = 0; i < 6; i++)
            {
                CleanOp op = all[i];
                int y = 38 + i * 56;
                chkOps[(int)op] = At(ops, Ui.Chk(Cleaner.OpName(op), Theme.Bg), 14, y);
                chkOps[(int)op].Font = Theme.Bold;
                risks[i] = new RiskTag(Cleaner.OpRisk(op)); ops.Controls.Add(risks[i]);
                descs[i] = Lb(ops, Cleaner.OpDesc(op), 36, y + 24, Theme.Small, Theme.Dim);
                descs[i].AutoSize = false;
            }
            InkButton b1 = At(ops, Ui.Btn("温和", false, 72, 30), 14, 382);
            InkButton b2 = At(ops, Ui.Btn("标准", false, 72, 30), 92, 382);
            InkButton b3 = At(ops, Ui.Btn("深度", false, 72, 30), 170, 382);
            btnRunSel = Ui.Btn("立即执行所选", true, 150, 30); ops.Controls.Add(btnRunSel);
            ops.Resize += delegate
            {
                for (int i = 0; i < 6; i++)
                {
                    risks[i].Location = new Point(ops.Width - S(14) - risks[i].Width, S(38 + i * 56 + 1));
                    descs[i].Size = new Size(ops.Width - S(52), S(32));
                }
                btnRunSel.Location = new Point(ops.Width - S(14) - btnRunSel.Width, S(382));
            };
            b1.Click += delegate { SetOps(Cleaner.Profile(0)); };
            b2.Click += delegate { SetOps(Cleaner.Profile(1)); };
            b3.Click += delegate { SetOps(Cleaner.Profile(2)); };
            btnRunSel.Click += delegate { DoRunSelected(); };
            SetOps(Cleaner.Profile(0));

            // ---- 结果卡 ----
            resCard = Sec(resTitle); resCard.Margin = new Padding(0);
            lc.Controls.Add(resCard, 0, 1);
            lvRes = new DarkList();
            string[] rc2 = { "项目", "清理前", "清理后", "变化" };
            int[] rw = { 130, 100, 100, 110 };
            for (int i = 0; i < 4; i++)
            {
                ColumnHeader h = new ColumnHeader(); h.Text = rc2[i]; h.Width = S(rw[i]);
                if (i > 0) h.TextAlign = HorizontalAlignment.Right;
                lvRes.Columns.Add(h);
            }
            foreach (string nm in new string[] { "可用内存", "进程使用", "备用(缓存)", "修改页", "空闲", "已提交" })
            {
                ListViewItem ph = new ListViewItem(nm); ph.UseItemStyleForSubItems = false;
                DarkList.SetCell(ph, 0, nm, Theme.Main);
                DarkList.SetCell(ph, 1, "—", Theme.Dim); DarkList.SetCell(ph, 2, "—", Theme.Dim); DarkList.SetCell(ph, 3, "—", Theme.Dim);
                lvRes.Items.Add(ph);
            }
            lblOps = Ui.L("还没有执行过清理。点右上角「智能清理」,或在上方勾选操作后执行。", Theme.Small, Theme.Dim, Theme.Bg);
            lblOps.AutoSize = false;
            resCard.Controls.Add(lvRes); resCard.Controls.Add(lblOps);
            resCard.Resize += delegate
            {
                // 表不超出卡片(卡片再矮时表自己出滚动条,不会切掉半行),说明文字跟在表下面
                lvRes.SetBounds(S(2), S(32), resCard.Width - S(4), Math.Min(S(188), Math.Max(S(60), resCard.Height - S(34))));
                int oy = lvRes.Bottom + S(6);
                lblOps.SetBounds(S(14), oy, resCard.Width - S(28), Math.Max(S(20), resCard.Height - oy - S(8)));
            };

            // ---- 自动策略卡 ----
            Section au = Sec("AUTO|自动策略"); au.Margin = new Padding(0);
            tl.Controls.Add(au, 1, 0);
            Config c = Config.Cur;
            chkAuto = At(au, Ui.Chk("启用自动策略(默认关闭)", Theme.Bg), 14, 36); chkAuto.Font = Theme.Bold;
            lblAutoStatus = Lb(au, "", 14, 66, Theme.Small, Theme.Dim);
            lblAutoStatus.AutoSize = false; lblAutoStatus.Size = new Size(S(380), S(18)); lblAutoStatus.AutoEllipsis = true;
            Lb(au, "可用物理内存低于", 14, 102, Theme.Base, Theme.Main); nudAvail = At(au, Ui.Num(1, 60, c.AutoAvailPct, 70), 200, 98); Lb(au, "% 时清理", 278, 102, Theme.Small, Theme.Dim);
            Lb(au, "已提交占上限高于", 14, 134, Theme.Base, Theme.Main); nudCommit = At(au, Ui.Num(50, 99, c.AutoCommitPct, 70), 200, 130); Lb(au, "% 时仅告警", 278, 134, Theme.Small, Theme.Dim);
            Lb(au, "条件需持续", 14, 166, Theme.Base, Theme.Main); nudHold = At(au, Ui.Num(3, 600, c.AutoHoldSec, 70), 200, 162); Lb(au, "秒(过滤瞬时波动)", 278, 166, Theme.Small, Theme.Dim);
            Lb(au, "两次清理间隔≥", 14, 198, Theme.Base, Theme.Main); nudCool = At(au, Ui.Num(30, 7200, c.AutoCooldownSec, 70), 200, 194); Lb(au, "秒(冷却)", 278, 198, Theme.Small, Theme.Dim);
            Lb(au, "自动清理方案", 14, 230, Theme.Base, Theme.Main); cmbProfile = At(au, Ui.Combo(new string[] { "温和", "标准", "深度" }, 100), 200, 226); cmbProfile.SelectedIndex = c.AutoProfile;
            Lb(au, "仅修剪工作集≥", 14, 262, Theme.Base, Theme.Main); nudTrimMin = At(au, Ui.Num(10, 8192, c.TrimMinMB, 70), 200, 258); Lb(au, "MB 的空闲进程", 278, 262, Theme.Small, Theme.Dim);
            Lb(au, "单次修剪预算", 14, 294, Theme.Base, Theme.Main); nudBudget = At(au, Ui.Num(128, 65536, c.TrimBudgetMB, 70), 200, 290); Lb(au, "MB(防止写盘突发)", 278, 294, Theme.Small, Theme.Dim);
            chkGuard = At(au, Ui.Chk("游戏守护:全屏/游戏时不自动清理", Theme.Bg), 14, 332);
            chkNotify = At(au, Ui.Chk("自动清理/告警时弹出托盘通知", Theme.Bg), 14, 362);
            Label note = Lb(au, "原则:自动策略只在「物理内存」真正不足时才出手;「提交量」过高清理无效,所以只告警不动手。游戏守护期间即使内存危急,也只做最温和的后台修剪。", 14, 402, Theme.Small, Theme.Dim);
            note.AutoSize = false; note.Size = new Size(S(380), S(80));
            au.Resize += delegate { lblAutoStatus.Width = au.Width - S(28); note.Width = au.Width - S(28); };

            chkGuard.Checked = c.GameGuard; chkNotify.Checked = c.NotifyAuto; chkAuto.Checked = c.AutoEnabled;
            chkAuto.CheckedChanged += delegate { if (syncing) return; Config.Cur.AutoEnabled = chkAuto.Checked; Config.Cur.Save(); SetStatus("自动策略已" + (chkAuto.Checked ? "启用" : "关闭")); };
            chkGuard.CheckedChanged += delegate { if (syncing) return; Config.Cur.GameGuard = chkGuard.Checked; Config.Cur.Save(); };
            chkNotify.CheckedChanged += delegate { if (syncing) return; Config.Cur.NotifyAuto = chkNotify.Checked; Config.Cur.Save(); };
            cmbProfile.SelectedIndexChanged += delegate { if (syncing) return; Config.Cur.AutoProfile = cmbProfile.SelectedIndex; Config.Cur.Save(); };
            NumHook(nudAvail, delegate(int v) { Config.Cur.AutoAvailPct = v; });
            NumHook(nudCommit, delegate(int v) { Config.Cur.AutoCommitPct = v; });
            NumHook(nudHold, delegate(int v) { Config.Cur.AutoHoldSec = v; });
            NumHook(nudCool, delegate(int v) { Config.Cur.AutoCooldownSec = v; });
            NumHook(nudTrimMin, delegate(int v) { Config.Cur.TrimMinMB = v; });
            NumHook(nudBudget, delegate(int v) { Config.Cur.TrimBudgetMB = v; });
            return page;
        }

        void SetOps(List<CleanOp> l)
        {
            for (int i = 0; i < chkOps.Length; i++) chkOps[i].Checked = l.Contains((CleanOp)i);
        }

        void DoRunSelected()
        {
            List<CleanOp> l = new List<CleanOp>();
            for (int i = 0; i < chkOps.Length; i++) if (chkOps[i].Checked) l.Add((CleanOp)i);
            if (l.Count == 0) { SetStatus("请至少勾选一项清理操作。"); return; }
            if (l.Contains(CleanOp.EmptyAll) || l.Contains(CleanOp.StandbyAll))
            {
                string warn = (l.Contains(CleanOp.EmptyAll) ? "「清空所有进程工作集」会让正在使用的程序集中缺页,可能卡顿 1~2 秒。\n" : "")
                    + (l.Contains(CleanOp.StandbyAll) ? "「清空全部备用列表」会丢掉文件缓存,之后读盘/启动程序会暂时变慢。\n" : "")
                    + (Sampler.I.Latest == null ? "\n" : "\n当前内存" + Sampler.I.Latest.LevelText + "(可用 " + Fmt.Bytes(Sampler.I.Latest.Avail) + ")。") + "仍要继续吗?";
                if (MessageBox.Show(this, warn, "高代价操作确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            RunClean(l, "手动/自选");
        }

        public void SyncAutoUi()
        {
            if (InvokeRequired) { BeginInvoke(new Action(SyncAutoUi)); return; }
            syncing = true;
            chkAuto.Checked = Config.Cur.AutoEnabled;
            syncing = false;
        }

        void UpdateCleanPage()
        {
            lblAutoStatus.Text = "状态:" + Auto.Status;
            if (chkAuto.Checked != Config.Cur.AutoEnabled) SyncAutoUi();
            btnRunSel.Enabled = !Cleaner.Busy;
        }

        void AddResRow(string name, ulong b, ulong a, int goodWhen)   // goodWhen: 1 增加是好事, -1 减少是好事, 0 中性
        {
            long d = (long)a - (long)b;
            ListViewItem it = new ListViewItem(name);
            it.UseItemStyleForSubItems = false;
            DarkList.SetCell(it, 0, name, Theme.Main);
            DarkList.SetCell(it, 1, Fmt.Bytes(b), Theme.Dim);
            DarkList.SetCell(it, 2, Fmt.Bytes(a), Theme.Main);
            bool tiny = Math.Abs(d) < 64L * 1048576;   // 小于 64MB 属于系统自然波动,不着色
            Color c = tiny || goodWhen == 0 ? Theme.Dim : ((d > 0) == (goodWhen > 0) ? Theme.Main : Theme.Warn);
            DarkList.SetCell(it, 3, tiny ? "—" : Fmt.Signed(d), c);
            lvRes.Items.Add(it);
        }

        void ShowReport(CleanReport r)
        {
            resCard.Title = "RESULT|" + r.Source + " · " + r.Time.ToString("HH:mm:ss") + " · 耗时 " + r.TotalMs + "ms";
            lvRes.BeginUpdate();
            lvRes.Items.Clear();
            MemSnap b = r.Before, a = r.After;
            AddResRow("可用内存", b.Avail, a.Avail, 1);
            AddResRow("进程使用", b.InUse, a.InUse, -1);
            AddResRow("备用(缓存)", b.Standby, a.Standby, 0);
            AddResRow("修改页", b.Modified, a.Modified, -1);
            AddResRow("空闲", b.Free, a.Free, 1);
            AddResRow("已提交", b.CommitTotal, a.CommitTotal, -1);
            lvRes.EndUpdate();
            lvRes.Sync();
            StringBuilder sb = new StringBuilder();
            foreach (OpResult o in r.Ops)
                sb.AppendLine((o.Ok ? "✓ " : (o.Skipped ? "– " : "✗ ")) + Cleaner.OpName(o.Op) + "(" + o.Ms + "ms):" + o.Msg);
            if (a.Modified > b.Modified + 512UL * 1048576UL)
                sb.AppendLine("提示:修改页增加了 " + Fmt.Bytes(a.Modified - b.Modified) + ",这是被修剪的脏页正在写入页面文件,写完后会自动转为可用内存。");
            lblOps.Text = sb.ToString().TrimEnd();
        }

        // ============================ 规则页 ============================
        DarkList lvRules;
        TextBox txtRName, txtProtect, txtGames;
        DarkCombo cmbRMem, cmbRPri, cmbREco, cmbRIo, cmbRAff;
        NumericUpDown nudRWs, nudRTrim;
        InkCheck chkRHard, chkRulesOn;
        static readonly string[] MemChoices = { "不改", "5 正常", "4 稍低", "3 中", "2 低", "1 极低" };
        static readonly string[] PriChoices = { "不改", "空闲", "低于正常", "正常", "高于正常", "高" };
        static readonly string[] EcoChoices = { "不改", "开启", "关闭", "系统默认" };
        static readonly string[] IoChoices = { "不改", "极低", "低", "正常" };
        static readonly string[] AffChoices = { "不改", "全部", "前半", "后半", "每核一线程" };

        Panel BuildRulesPage()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg;
            TableLayoutPanel tl = new TableLayoutPanel();
            tl.Dock = DockStyle.Fill; tl.ColumnCount = 2; tl.RowCount = 1; tl.BackColor = Theme.Bg;
            tl.Padding = new Padding(S(16), S(10), S(16), S(12));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            page.Controls.Add(tl);

            Section lc = Sec("RULES|按进程名永久生效的资源分配"); lc.Margin = new Padding(0, 0, S(12), 0);
            tl.Controls.Add(lc, 0, 0);
            lvRules = new DarkList();
            string[] cn = { "进程名", "内存优先级", "CPU 优先级", "工作集上限", "效率模式", "超限修剪", "I/O", "CPU 范围" };
            int[] cw = { 150, 86, 92, 108, 80, 86, 56, 100 };
            for (int i = 0; i < cn.Length; i++) { ColumnHeader h = new ColumnHeader(); h.Text = cn[i]; h.Width = S(cw[i]); lvRules.Columns.Add(h); }
            lvRules.EmptyText = "还没有规则。\n在「进程」页选中进程、调整后点「保存为规则」,或在下方手动添加。";
            lc.Controls.Add(lvRules);

            Panel ed = new Panel(); ed.BackColor = Theme.Bg; lc.Controls.Add(ed);
            Lb(ed, "进程名", 12, 14, Theme.Base, Theme.Main); txtRName = At(ed, Ui.Txt(160), 66, 11);
            Label lRMem = Lb(ed, "内存优先级", 250, 14, Theme.Base, Theme.Main); cmbRMem = At(ed, Ui.Combo(MemChoices, 86), 334, 10);
            Label lRPri = Lb(ed, "CPU 优先级", 436, 14, Theme.Base, Theme.Main); cmbRPri = At(ed, Ui.Combo(PriChoices, 100), 518, 10);
            Lb(ed, "效率模式", 12, 54, Theme.Base, Theme.Main); cmbREco = At(ed, Ui.Combo(EcoChoices, 100), 80, 50);
            Lb(ed, "工作集上限", 200, 54, Theme.Base, Theme.Main); nudRWs = At(ed, Ui.Num(0, 262144, 0, 80), 280, 50); Lb(ed, "MB", 364, 55, Theme.Small, Theme.Dim);
            chkRHard = At(ed, Ui.Chk("硬上限", Theme.Bg), 398, 52);
            Label lRTrim = Lb(ed, "超限修剪", 486, 54, Theme.Base, Theme.Main); nudRTrim = At(ed, Ui.Num(0, 262144, 0, 74), 556, 50); Label lRTrimMB = Lb(ed, "MB", 634, 55, Theme.Small, Theme.Dim);
            Lb(ed, "I/O 优先级", 12, 94, Theme.Base, Theme.Main); cmbRIo = At(ed, Ui.Combo(IoChoices, 90), 92, 90);
            Lb(ed, "CPU 范围", 200, 94, Theme.Base, Theme.Main); cmbRAff = At(ed, Ui.Combo(AffChoices, 120), 262, 90);
            Label hint = Lb(ed, "「不改」/ 0 = 不处理该项。规则在进程启动(或被首次发现)时套用一次;「超限修剪」只在进程处于后台且空闲时,按至少 2 分钟的间隔执行。内置保护的系统进程不会被规则触碰。", 12, 132, Theme.Small, Theme.Dim);
            hint.AutoSize = false; hint.Size = new Size(S(640), S(34));
            InkButton bAdd = At(ed, Ui.Btn("添加 / 更新", true, 120, 30), 12, 172);
            InkButton bDel = At(ed, Ui.Btn("删除所选", false, 110, 30), 142, 172);
            lc.Resize += delegate
            {
                ed.SetBounds(S(2), lc.Height - S(212), lc.Width - S(4), S(210));
                hint.Width = ed.Width - S(24);
                // 窄(最小窗口):进程名框缩到 140,第一行后面的控件左移;「超限修剪」挪到第三行「CPU 范围」后面,不伸出卡片
                bool narrow = ed.Width < S(672);
                int d = narrow ? -S(20) : 0, tx = narrow ? 400 : 486, ty = narrow ? 90 : 50;
                txtRName.Width = S(160) + d;
                lRMem.Left = S(250) + d; cmbRMem.Left = S(334) + d; lRPri.Left = S(436) + d; cmbRPri.Left = S(518) + d;
                lRTrim.Location = new Point(S(tx), S(ty + 4)); nudRTrim.Location = new Point(S(tx + 70), S(ty)); lRTrimMB.Location = new Point(S(tx + 148), S(ty + 5));
                lvRules.SetBounds(S(2), S(32), lc.Width - S(4), lc.Height - S(32) - S(214));
            };
            lvRules.SelectedIndexChanged += delegate
            {
                if (lvRules.SelectedItems.Count == 0) return;
                ProcRule r = (ProcRule)lvRules.SelectedItems[0].Tag;
                txtRName.Text = r.Name; cmbRMem.SelectedIndex = Math.Max(0, Math.Min(5, r.MemPrio == 0 ? 0 : 6 - r.MemPrio));
                cmbRPri.SelectedIndex = Math.Max(0, Math.Min(5, r.PriClass)); cmbREco.SelectedIndex = Math.Max(0, Math.Min(3, r.Eco));
                cmbRIo.SelectedIndex = Math.Max(0, Math.Min(3, r.IoPrio)); cmbRAff.SelectedIndex = Math.Max(0, Math.Min(4, r.Affinity));
                nudRWs.Value = Math.Min(nudRWs.Maximum, r.WsMaxMB); chkRHard.Checked = r.WsHard; nudRTrim.Value = Math.Min(nudRTrim.Maximum, r.TrimOverMB);
            };
            bAdd.Click += delegate { DoRuleAdd(); };
            bDel.Click += delegate { DoRuleDel(); };

            Section rc = Sec("LISTS|名单与开关"); rc.Margin = new Padding(0);
            tl.Controls.Add(rc, 1, 0);
            chkRulesOn = At(rc, Ui.Chk("启用规则引擎(新进程出现时自动套用)", Theme.Bg), 14, 36);
            chkRulesOn.Checked = Config.Cur.RulesEnabled;
            chkRulesOn.CheckedChanged += delegate { Config.Cur.RulesEnabled = chkRulesOn.Checked; Config.Cur.Save(); };
            Lb(rc, "保护名单 —— 自动清理和规则永不修剪(每行一个)", 14, 72, Theme.Small, Theme.Dim);
            txtProtect = At(rc, Ui.Txt(300), 14, 94); txtProtect.Multiline = true; txtProtect.ScrollBars = ScrollBars.Vertical; txtProtect.Height = S(120); txtProtect.Text = Config.Cur.ProtectText.Replace(",", "\r\n"); Ui.ScrollTheme(txtProtect);
            Lb(rc, "游戏名单 —— 它在前台时,自动策略避让(每行一个)", 14, 226, Theme.Small, Theme.Dim);
            txtGames = At(rc, Ui.Txt(300), 14, 248); txtGames.Multiline = true; txtGames.ScrollBars = ScrollBars.Vertical; txtGames.Height = S(120); txtGames.Text = Config.Cur.GamesText.Replace(",", "\r\n"); Ui.ScrollTheme(txtGames);
            InkButton bSave = At(rc, Ui.Btn("保存名单", true, 110, 30), 14, 380);
            Label bi = Lb(rc, "内置永久保护(不可更改):System、Registry、Memory Compression、csrss、wininit、services、lsass、winlogon、dwm、audiodg 等。\n界面敏感(自动修剪一律跳过):explorer、sihost、ctfmon、StartMenuExperienceHost、SearchHost 等 —— 修剪它们会让界面卡一下。", 14, 424, Theme.Small, Theme.Dim);
            bi.AutoSize = false; bi.Size = new Size(S(300), S(110));
            rc.Resize += delegate { txtProtect.Width = rc.Width - S(28); txtGames.Width = rc.Width - S(28); bi.Width = rc.Width - S(28); };
            bSave.Click += delegate
            {
                Config.Cur.ProtectText = string.Join(",", Config.SplitNames(txtProtect.Text).ToArray());
                Config.Cur.GamesText = string.Join(",", Config.SplitNames(txtGames.Text).ToArray());
                Config.Cur.RebuildSets(); Config.Cur.Save();
                txtProtect.Text = Config.Cur.ProtectText.Replace(",", "\r\n"); txtGames.Text = Config.Cur.GamesText.Replace(",", "\r\n");
                SetStatus("名单已保存(进程名不区分大小写,省略 .exe 会自动补全)。");
            };
            RefreshRulesList();
            return page;
        }

        void RefreshRulesList()
        {
            lvRules.BeginUpdate();
            lvRules.Items.Clear();
            List<ProcRule> rules;
            lock (Config.Cur.Gate) { rules = new List<ProcRule>(Config.Cur.Rules); }
            foreach (ProcRule r in rules)
            {
                ListViewItem it = new ListViewItem(r.Name); it.UseItemStyleForSubItems = false; it.Tag = r;
                DarkList.SetCell(it, 0, r.Name, Theme.Main);
                DarkList.SetCell(it, 1, r.MemPrio == 0 ? "—" : r.MemPrio.ToString(), r.MemPrio == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 2, r.PriClass == 0 ? "—" : ProcCtl.PriNames[r.PriClass - 1], r.PriClass == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 3, r.WsMaxMB == 0 ? "—" : r.WsMaxMB + " MB " + (r.WsHard ? "(硬)" : "(软)"), r.WsMaxMB == 0 ? Theme.Dim : (r.WsHard ? Theme.Warn : Theme.Main));
                DarkList.SetCell(it, 4, r.Eco == 0 ? "—" : EcoChoices[r.Eco], r.Eco == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 5, r.TrimOverMB == 0 ? "—" : r.TrimOverMB + " MB", r.TrimOverMB == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 6, r.IoPrio == 0 ? "—" : IoChoices[r.IoPrio], r.IoPrio == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 7, r.Affinity == 0 ? "—" : AffChoices[r.Affinity], r.Affinity == 0 ? Theme.Dim : Theme.Main);
                lvRules.Items.Add(it);
            }
            lvRules.EndUpdate();
            lvRules.Sync();
        }

        // 带工作集硬上限的规则:以后这个程序每次启动都会被强制限制,先确认一次(进程页「应用设置」用硬上限时也会问)
        bool ConfirmHardRule(string name, int mb)
        {
            return MessageBox.Show(this, "这条规则带工作集硬上限(" + mb + " MB):以后每次 " + name + " 启动都会被强制限制在这个大小,超出的页被换出。\n如果它确实需要更多内存,会出现剧烈换页和卡顿。\n\n确定保存吗?", "硬上限规则确认",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        void DoRuleAdd()
        {
            string name = Config.NormName(txtRName.Text);
            if (name.Length == 0) { SetStatus("请填写进程名,例如 chrome.exe。"); return; }
            if (Protect.IsCritical(name)) { SetStatus(name + " 是系统关键进程,不允许建立规则。"); return; }
            ProcRule r = new ProcRule();
            r.Name = name;
            r.MemPrio = cmbRMem.SelectedIndex == 0 ? 0 : 6 - cmbRMem.SelectedIndex;
            r.PriClass = cmbRPri.SelectedIndex; r.Eco = cmbREco.SelectedIndex;
            r.WsMaxMB = (int)nudRWs.Value; r.WsHard = chkRHard.Checked; r.TrimOverMB = (int)nudRTrim.Value;
            r.IoPrio = cmbRIo.SelectedIndex; r.Affinity = cmbRAff.SelectedIndex;
            if (r.WsHard && r.WsMaxMB > 0 && !ConfirmHardRule(name, r.WsMaxMB)) return;
            lock (Config.Cur.Gate)
            {
                Config.Cur.Rules.RemoveAll(delegate(ProcRule x) { return string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase); });
                Config.Cur.Rules.Add(r);
            }
            Config.Cur.Save(); RefreshRulesList();
            SetStatus("规则已保存:" + name);
        }

        void DoRuleDel()
        {
            if (lvRules.SelectedItems.Count == 0) { SetStatus("请先在列表里选中一条规则。"); return; }
            ProcRule r = (ProcRule)lvRules.SelectedItems[0].Tag;
            lock (Config.Cur.Gate) { Config.Cur.Rules.Remove(r); }
            Config.Cur.Save(); RefreshRulesList();
            SetStatus("已删除规则:" + r.Name + "(已被它改过的进程要重启或在「进程」页恢复默认才会还原)");
        }

        // ============================ 设置页 ============================
        DarkList lvLog;
        long logSeq;
        InkCheck chkTray, chkElev, chkStartup, chkMini, chkMiniTop, chkMiniFade, chkHotkeys, chkRunaway, chkGpu, chkNvml, chkPower, chkVramTop, chkThermal, chkFans, chkIo;
        DarkCombo cmbInterval, cmbVramMs, cmbPowerMs, cmbNvmlMs, cmbProcMs, cmbHiddenMs, cmbThermalMs, cmbFanMs, cmbIoMs;
        Segmented segSet, segPreset;
        Panel pSetGeneral, pSetMonitor, setPage, setTabBar;
        Section secGeneral, secAppear, secFloat, secLog;
        Label lblPresetNote, lblSelfCost;
        NumericUpDown nudLeak, nudRunaway;
        Segmented segTheme, segOpacity, segStyle;
        Label lblHotkeyState, lblKeys;
        static readonly int[] OpacityLevels = { 100, 90, 80, 70, 60 };

        Panel BuildSettingsPage()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg; setPage = page;
            // 「常规与外观」:四张卡片(常规 / 外观 / 悬浮窗 / 日志),窗口矮时整页可以上下滚
            pSetGeneral = new Panel(); pSetGeneral.Dock = DockStyle.Fill; pSetGeneral.BackColor = Theme.Bg; pSetGeneral.AutoScroll = true;
            Ui.ScrollTheme(pSetGeneral);
            pSetMonitor = BuildMonitorPanel(); pSetMonitor.Visible = false;
            // 顶部的分页条:常规与外观 | 监看与刷新 | 规则与名单(先加填满的面板,再加顶边的条,和主窗口外框同样的顺序)
            Panel tabBar = new Panel(); tabBar.Dock = DockStyle.Top; tabBar.Height = S(46); tabBar.BackColor = Theme.Bg; setTabBar = tabBar;
            segSet = new Segmented(new string[] { "常规与外观", "监看与刷新", "规则与名单" }, 16); segSet.Location = new Point(S(16), S(10));
            tabBar.Controls.Add(segSet);
            segSet.SelectedChanged += delegate
            {
                int k = segSet.SelectedIndex;
                pSetGeneral.Visible = k == 0; pSetMonitor.Visible = k == 1;
                if (pages != null && pages[3] != null) { pages[3].Visible = k == 2; if (k == 2) pages[3].BringToFront(); }
                if (k == 0) SyncLayoutControls();
                if (k == 1) { SyncMonitorControls(); selfAt0 = DateTime.MinValue; UpdateSelfCost(); }
            };
            page.Controls.Add(pSetGeneral); page.Controls.Add(pSetMonitor); page.Controls.Add(tabBar);

            // ---- 常规 ----
            Section g = new Section(); g.Title = "GENERAL|常规"; secGeneral = g;
            Config c = Config.Cur;
            chkTray = At(g, Ui.Chk("关闭窗口时最小化到托盘(继续在后台监控)", Theme.Bg), 14, 38); chkTray.Checked = c.CloseToTray;
            chkElev = At(g, Ui.Chk("启动时自动请求管理员权限(推荐)", Theme.Bg), 14, 66); chkElev.Checked = c.AutoElevate;
            chkStartup = At(g, Ui.Chk("开机登录后自动启动(最高权限,计划任务;需先提权)", Theme.Bg), 14, 94); chkStartup.Checked = c.StartWithWindows;
            chkHotkeys = At(g, Ui.Chk("启用全局热键(悬浮窗 / 配色 / 智能清理,窗口最小化时也有效)", Theme.Bg), 14, 122); chkHotkeys.Checked = c.GlobalHotkeys;
            lblHotkeyState = Lb(g, "", 36, 148, Theme.Small, Theme.Dim);
            Lb(g, "泄漏判定:增长 ≥", 14, 186, Theme.Base, Theme.Main);
            nudLeak = At(g, Ui.Num(1, 500, c.LeakMBPerMin, 66), 130, 182); Lb(g, "MB/分钟(持续 ≥3 分钟且线性)", 202, 186, Theme.Small, Theme.Dim);
            chkRunaway = At(g, Ui.Chk("后台进程连续满核 ≥", Theme.Bg), 14, 224); chkRunaway.Checked = c.RunawayAlert;
            nudRunaway = At(g, Ui.Num(2, 600, c.RunawayMin, 60), 168, 221); Lb(g, "分钟时提醒(只提醒,不动手)", 236, 226, Theme.Small, Theme.Dim);
            Lb(g, "监看哪些内容、多久刷新一次:见上方「监看与刷新」分页(含一键档位:实时 / 均衡 / 省资源)。", 14, 268, Theme.Small, Theme.Dim);
            InkButton bDir = At(g, Ui.Btn("打开数据文件夹", false, 130, 30), 14, 304);
            InkButton bLog = At(g, Ui.Btn("打开日志文件", false, 130, 30), 154, 304);
            Label n = Lb(g, "采样线程以低优先级运行,窗口和悬浮窗都不可见时自动降到托盘采样间隔(默认 3 秒)并停止读取显存和功耗;清理操作在后台模式线程里限速执行。配置保存在数据文件夹的「" + Config.AppName + ".ini」。", 14, 348, Theme.Small, Theme.Dim);
            n.AutoSize = false; n.Size = new Size(S(560), S(34));
            g.Resize += delegate { n.Width = g.Width - S(28); };

            chkTray.CheckedChanged += delegate { Config.Cur.CloseToTray = chkTray.Checked; Config.Cur.Save(); };
            chkElev.CheckedChanged += delegate { Config.Cur.AutoElevate = chkElev.Checked; Config.Cur.Save(); };
            chkStartup.CheckedChanged += delegate
            {
                if (syncing) return;
                string msg;
                if (Startup.Set(chkStartup.Checked, out msg)) { Config.Cur.StartWithWindows = chkStartup.Checked; Config.Cur.Save(); SetStatus(msg); }
                else { syncing = true; chkStartup.Checked = !chkStartup.Checked; syncing = false; SetStatus(msg); }
            };
            chkHotkeys.CheckedChanged += delegate { Config.Cur.GlobalHotkeys = chkHotkeys.Checked; Config.Cur.Save(); RegisterHotkeys(); };
            NumHook(nudLeak, delegate(int v) { Config.Cur.LeakMBPerMin = v; });
            chkRunaway.CheckedChanged += delegate { Config.Cur.RunawayAlert = chkRunaway.Checked; Config.Cur.Save(); };
            NumHook(nudRunaway, delegate(int v) { Config.Cur.RunawayMin = v; });
            bDir.Click += delegate { try { Process.Start("explorer.exe", "\"" + Config.Dir.TrimEnd('\\') + "\""); } catch { } };
            bLog.Click += delegate
            {
                try
                {
                    if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
                    else SetStatus("还没有日志文件。");
                }
                catch { }
            };

            // ---- 外观 ----
            Section ap = new Section(); ap.Title = "APPEARANCE|外观与迷你悬浮窗"; secAppear = ap;
            Lb(ap, "配色", 14, 40, Theme.Base, Theme.Main);
            segTheme = At(ap, new Segmented(new string[] { "纸色", "墨底" }, 22), 70, 34);
            segTheme.SelectedIndex = Theme.Dark ? 1 : 0;
            segTheme.SelectedChanged += delegate { if (!syncing) SetTheme(segTheme.SelectedIndex == 1); };
            Lb(ap, "紧凑卡样式", 14, 86, Theme.Base, Theme.Main);
            segStyle = At(ap, new Segmented(new string[] { "墨滴双圆", "刻度尺墨滴" }, 14), 100, 80);
            segStyle.SelectedIndex = c.CardStyle;
            segStyle.SelectedChanged += delegate { if (!syncing) SetCardStyle(segStyle.SelectedIndex); };
            chkMini = At(ap, Ui.Chk("迷你悬浮窗(置顶小窗,可拖动、可缩放)", Theme.Bg), 14, 128); chkMini.Checked = c.MiniOn;
            chkMiniTop = At(ap, Ui.Chk("悬浮窗始终置顶", Theme.Bg), 14, 156); chkMiniTop.Checked = c.MiniTop;
            chkMiniFade = At(ap, Ui.Chk("全屏/游戏时悬浮窗自动淡出并穿透点击", Theme.Bg), 14, 184); chkMiniFade.Checked = c.MiniFade;
            Lb(ap, "悬浮窗透明度", 14, 226, Theme.Base, Theme.Main);
            segOpacity = At(ap, new Segmented(new string[] { "100%", "90%", "80%", "70%", "60%" }, 10), 14, 250);
            int oi = 0; for (int i = 0; i < OpacityLevels.Length; i++) if (c.MiniOpacity <= OpacityLevels[i]) oi = i;
            segOpacity.SelectedIndex = oi;
            lblKeys = Lb(ap, "窗口在前台时:Ctrl+B 纸色/墨底   Ctrl+M 悬浮窗\n Ctrl+1~4 切页   Esc 从详情返回总览   F5 立即刷新\n任何时候(全局):—", 14, 300, Theme.Small, Theme.Dim);
            lblKeys.AutoSize = false; lblKeys.Size = new Size(S(330), S(62));
            ap.Resize += delegate { lblKeys.Width = Math.Max(S(200), ap.Width - S(28)); };
            chkMini.CheckedChanged += delegate { if (!syncing) SetMini(chkMini.Checked); };
            chkMiniTop.CheckedChanged += delegate { Config.Cur.MiniTop = chkMiniTop.Checked; Config.Cur.Save(); if (mini != null && !mini.IsDisposed) mini.SetTop(chkMiniTop.Checked); };
            chkMiniFade.CheckedChanged += delegate
            {
                Config.Cur.MiniFade = chkMiniFade.Checked; Config.Cur.Save();
                if (!chkMiniFade.Checked && mini != null && !mini.IsDisposed) mini.SetGaming(false);
            };
            segOpacity.SelectedChanged += delegate
            {
                int p = OpacityLevels[segOpacity.SelectedIndex];
                if (mini != null && !mini.IsDisposed) mini.SetOpacityPercent(p); else { Config.Cur.MiniOpacity = p; Config.Cur.Save(); }
            };

            // ---- 悬浮窗的形态与显示项 ----
            secFloat = BuildFloatSection();

            // ---- 日志 ----
            Section lg = new Section(); lg.Title = "LOG|运行日志(同时写入 logs\\" + Config.AppName + ".log)"; secLog = lg;
            lvLog = new DarkList();
            string[] hn = { "时间", "级别", "内容" };
            int[] hw = { 150, 64, 900 };
            for (int i = 0; i < 3; i++) { ColumnHeader h = new ColumnHeader(); h.Text = hn[i]; h.Width = S(hw[i]); lvLog.Columns.Add(h); }
            lvLog.EmptyText = "暂无日志";
            lg.Controls.Add(lvLog);
            lg.Resize += delegate { lvLog.SetBounds(S(2), S(32), lg.Width - S(4), lg.Height - S(34)); };

            // ---- 更新与支持(Update 部分,见 MainForm.Update.cs)----
            BuildUpdateSection();

            pSetGeneral.Controls.Add(g); pSetGeneral.Controls.Add(ap); pSetGeneral.Controls.Add(secFloat); pSetGeneral.Controls.Add(lg); pSetGeneral.Controls.Add(secUpdate);
            pSetGeneral.Resize += delegate { LayoutGeneralTab(); };
            pSetGeneral.VisibleChanged += delegate { if (pSetGeneral.Visible) LayoutGeneralTab(); };
            return page;
        }

        // 常规与外观:第一行「常规 | 外观」,第二行「悬浮窗 | 日志」,第三行「更新与支持」(占满宽度);不够高就整页滚动
        bool layingGeneral;
        void LayoutGeneralTab()
        {
            if (layingGeneral || pSetGeneral.Width < 100) return;
            layingGeneral = true;
            try
            {
                int pad = S(16), gap = S(12), y0 = S(2), h1 = S(392), h3 = S(196);
                // 宽度按"要不要竖滚动条"先算好:原来用当时的 ClientSize,第一次排版后竖滚动条才出来,
                // 卡片比可见宽度多出 1 像素,底下多了一条横向滚动条
                int H = pSetGeneral.Height;
                bool vs = y0 + h1 + gap + S(344) + gap + h3 + S(12) > H;
                int W = pSetGeneral.Width - (vs ? SystemInformation.VerticalScrollBarWidth : 0);
                int colL = (int)((W - 2 * pad - gap) * 0.56), colR = W - 2 * pad - gap - colL;
                int h2 = Math.Max(S(344), H - y0 - h1 - gap - h3 - gap - S(12));      // 悬浮窗那张卡片要放下 9 行的排序列表
                int total = y0 + h1 + gap + h2 + gap + h3 + S(12);
                pSetGeneral.AutoScrollMinSize = new Size(0, vs ? total : 0);
                int oy = pSetGeneral.AutoScrollPosition.Y;
                secGeneral.SetBounds(pad, y0 + oy, colL, h1);
                secAppear.SetBounds(pad + colL + gap, y0 + oy, colR, h1);
                secFloat.SetBounds(pad, y0 + h1 + gap + oy, colL, h2);
                secLog.SetBounds(pad + colL + gap, y0 + h1 + gap + oy, colR, h2);
                secUpdate.SetBounds(pad, y0 + h1 + gap + h2 + gap + oy, W - 2 * pad, h3);
                // 按卡片的新位置重新算一次滚动范围:窗口在别的页面时被缩窄,切过来时滚动范围还停在旧的宽度,多出一条横向滚动条
                pSetGeneral.PerformLayout();
            }
            finally { layingGeneral = false; }
        }

        // ============================ 设置 · 悬浮窗的形态与显示项 ============================
        InkCheck chkMiniVm, chkTierDrag, chkTierHover;
        ReorderList rlMini;
        Segmented segTier;
        static readonly string[] MiniItemNames = { "提交量", "换页", "显存", "功耗", "温度 / 风扇", "CPU 占用 / 频率", "占用最大的进程", "磁盘与网络", "系统概况", "趋势小图" };
        // 悬浮窗大面板里可以排顺序的行(id → 上面 MiniItemNames 的下标)
        static int MiniIdx(string id)
        {
            switch (id) { case "pf": return 1; case "gpu": return 2; case "pw": return 3; case "tmp": return 4; case "cpu": return 5; case "top": return 6; case "io": return 7; case "sys": return 8; default: return 9; }
        }

        static bool MiniFlag(int i)
        {
            Config c = Config.Cur;
            switch (i) { case 0: return c.MiniShowVm; case 1: return c.MiniShowPf; case 2: return c.MiniShowGpu; case 3: return c.MiniShowPower; case 4: return c.MiniShowTemp;
                case 5: return c.MiniShowCpu; case 6: return c.MiniShowTop; case 7: return c.MiniShowIo; case 8: return c.MiniShowSys; default: return c.MiniShowSpark; }
        }
        static void SetMiniFlag(int i, bool v)
        {
            Config c = Config.Cur;
            switch (i) { case 0: c.MiniShowVm = v; break; case 1: c.MiniShowPf = v; break; case 2: c.MiniShowGpu = v; break; case 3: c.MiniShowPower = v; break; case 4: c.MiniShowTemp = v; break;
                case 5: c.MiniShowCpu = v; break; case 6: c.MiniShowTop = v; break; case 7: c.MiniShowIo = v; break; case 8: c.MiniShowSys = v; break; default: c.MiniShowSpark = v; break; }
        }

        void AfterMiniItemsChanged()
        {
            if (mini != null && !mini.IsDisposed) mini.ApplyConfig();
            if (card != null) card.Order = Config.Cur.MiniOrder();
            SyncWanted();
        }

        Section BuildFloatSection()
        {
            Section m = new Section(); m.Title = "FLOATING|悬浮窗的形态与显示项";
            Lb(m, "形态", 14, 42, Theme.Base, Theme.Main);
            segTier = At(m, new Segmented(MiniForm.TierNames, 12), 14, 66);
            segTier.SelectedChanged += delegate
            {
                if (syncing) return;
                int t = segTier.SelectedIndex;
                if (mini != null && !mini.IsDisposed) mini.SetTier(t, true);
                else { Config.Cur.MiniTier = t; Config.Cur.Save(); }
            };
            chkTierDrag = At(m, Ui.Chk("拖窗口边缘时自动变形", Theme.Bg), 14, 108); chkTierHover = At(m, Ui.Chk("鼠标移到小形态上时自动展开", Theme.Bg), 14, 136);
            chkTierDrag.CheckedChanged += delegate { if (syncing) return; Config.Cur.MiniTierDrag = chkTierDrag.Checked; Config.Cur.Save(); };
            chkTierHover.CheckedChanged += delegate { if (syncing) return; Config.Cur.MiniTierHover = chkTierHover.Checked; Config.Cur.Save(); };
            Label note = Lb(m, "拖悬浮窗的边缘:往里拖依次变成 迷你面板 → 灵动岛 → 气泡,往外拖变回来。小形态上双击回到大面板;鼠标移上去停一会儿临时展开。", 14, 174, Theme.Small, Theme.Dim);
            note.AutoSize = false; note.Size = new Size(S(300), S(70));

            Label hd = Lb(m, "大面板显示哪些、谁在前(放不下时后面的先藏)", 340, 42, Theme.Small, Theme.Dim);
            hd.AutoSize = false; hd.AutoEllipsis = true; hd.Size = new Size(S(320), S(18));
            chkMiniVm = At(m, Ui.Chk("提交量(和内存一起显示在最上面)", Theme.Bg), 340, 64);
            chkMiniVm.CheckedChanged += delegate { if (syncing) return; Config.Cur.MiniShowVm = chkMiniVm.Checked; Config.Cur.Save(); AfterMiniItemsChanged(); };
            rlMini = new ReorderList(); m.Controls.Add(rlMini);
            Label tip = Lb(m, "按住 ≡ 拖动排序,点名字勾选;悬浮窗里长按也能拖", 340, 0, Theme.Small, Theme.Dim);
            tip.AutoSize = false; tip.AutoEllipsis = true;
            rlMini.CheckChanged += delegate(string id, bool v) { if (syncing) return; SetMiniFlag(MiniIdx(id), v); Config.Cur.Save(); AfterMiniItemsChanged(); };
            rlMini.OrderChanged += delegate { if (syncing) return; Config.Cur.SetMiniOrder(rlMini.Order()); Config.Cur.Save(); AfterMiniItemsChanged(); };
            m.Resize += delegate
            {
                int rx = Math.Max(S(300), Math.Min(S(360), m.Width / 2 - S(10)));
                note.Width = Math.Max(S(120), rx - S(28));
                hd.Location = new Point(rx, S(42)); hd.Width = Math.Max(S(100), m.Width - rx - S(14));
                chkMiniVm.Location = new Point(rx, S(64));
                rlMini.SetBounds(rx, S(92), Math.Max(S(160), m.Width - rx - S(14)), Math.Min(rlMini.FullHeight, Math.Max(S(60), m.Height - S(92) - S(30))));
                tip.SetBounds(rx, rlMini.Bottom + S(4), Math.Max(S(100), m.Width - rx - S(14)), S(18));
            };
            SyncLayoutControls();
            return m;
        }

        // 把悬浮窗相关控件显示成和配置/悬浮窗当前状态一致(不写配置)
        void SyncLayoutControls()
        {
            if (rlMini == null) return;
            bool was = syncing; syncing = true;
            try
            {
                chkMiniVm.Checked = Config.Cur.MiniShowVm;
                List<ReorderList.Item> items = new List<ReorderList.Item>();
                foreach (string id in Config.Cur.MiniOrder()) items.Add(new ReorderList.Item(id, MiniItemNames[MiniIdx(id)], MiniFlag(MiniIdx(id))));
                rlMini.SetItems(items);
                segTier.SelectedIndex = mini != null && !mini.IsDisposed ? (mini.HoverExpanded ? Config.Cur.MiniTier : mini.Tier) : Config.Cur.MiniTier;
                chkTierDrag.Checked = Config.Cur.MiniTierDrag; chkTierHover.Checked = Config.Cur.MiniTierHover;
            }
            finally { syncing = was; }
        }
        // ============================ 设置页 · 监看与刷新 ============================
        static readonly int[] BaseOpts = { 1000, 2000, 5000, 10000 };
        static readonly int[] VramOpts = { 1000, 3000, 6000, 10000, 30000 };
        static readonly int[] PowerOpts = { 1000, 2000, 5000, 10000 };
        static readonly int[] NvmlOpts = { 1000, 2000, 5000, 10000 };
        static readonly int[] ProcOpts = { 2000, 5000, 10000, 30000 };
        static readonly int[] HiddenOpts = { 3000, 5000, 10000, 30000 };
        static readonly int[] ThermalOpts = { 1000, 2000, 5000, 10000 };
        static readonly int[] FanOpts = { 1000, 2000, 5000, 10000 };
        static readonly int[] IoOpts = { 1000, 2000, 5000, 10000 };
        static readonly string[] PresetDesc = {
            "实时:全部开启、刷新最勤,最耗资源",
            "均衡:默认设置,日常够用",
            "省资源:基础采样放慢到 2 秒,关掉显存排行、GPU 功耗、风扇和磁盘网络读取,温度 5 秒,进程表与托盘采样也放慢" };

        static string[] SecLabels(int[] ms, int def)
        {
            string[] r = new string[ms.Length];
            for (int i = 0; i < ms.Length; i++) r[i] = (ms[i] / 1000) + " 秒" + (ms[i] == def ? "(默认)" : "");
            return r;
        }
        static int NearestIdx(int[] ms, int v)
        {
            int best = 0;
            for (int i = 1; i < ms.Length; i++) if (Math.Abs(ms[i] - v) < Math.Abs(ms[best] - v)) best = i;
            return best;
        }

        Panel BuildMonitorPanel()
        {
            Panel host = new Panel(); host.Dock = DockStyle.Fill; host.BackColor = Theme.Bg;
            host.Padding = new Padding(S(16), S(2), S(16), S(12));
            Section m = Sec("MONITOR|监看内容与刷新频率"); m.Dock = DockStyle.Top; m.Height = S(594);
            host.Controls.Add(m);

            Lb(m, "监看档位", 14, 46, Theme.Base, Theme.Main);
            segPreset = At(m, new Segmented(Config.PresetNames, 20), 92, 40);
            lblPresetNote = Lb(m, "", 380, 46, Theme.Small, Theme.Dim);

            Lb(m, "监看项(勾选才读取)", 14, 94, Theme.Small, Theme.Dim);
            Lb(m, "刷新间隔", 372, 94, Theme.Small, Theme.Dim);
            Lb(m, "每次读取的代价 / 说明", 510, 94, Theme.Small, Theme.Dim);

            Lb(m, "内存 / 提交 / 换页(基础采样,常开)", 36, 127, Theme.Base, Theme.Main);
            cmbInterval = At(m, Ui.Combo(SecLabels(BaseOpts, 1000), 110), 372, 122);
            Lb(m, "所有监看项的节拍:其他项不会比它刷新得更快;越慢越省,自动策略和告警的反应也越慢", 510, 127, Theme.Small, Theme.Dim);

            chkGpu = At(m, Ui.Chk("显存总量与已用", Theme.Bg), 14, 162);
            Lb(m, "随基础采样读几个系统计数器,几乎不占 CPU", 510, 165, Theme.Small, Theme.Dim);

            chkVramTop = At(m, Ui.Chk("显存占用排行(按应用)", Theme.Bg), 14, 200);
            cmbVramMs = At(m, Ui.Combo(SecLabels(VramOpts, 3000), 110), 372, 198);
            Lb(m, "每次约 5 ms;概览排行、迷你窗小字、进程页「显存」列都靠它", 510, 203, Theme.Small, Theme.Dim);

            chkPower = At(m, Ui.Chk("CPU 功耗与电池", Theme.Bg), 14, 238);
            cmbPowerMs = At(m, Ui.Combo(SecLabels(PowerOpts, 1000), 110), 372, 236);
            Lb(m, "空闲时每次约 2~3 ms;整机忙时会到十几 ms,程序会自动放慢把它压在约 1% 以内。只读", 510, 241, Theme.Small, Theme.Dim);

            chkNvml = At(m, Ui.Chk("GPU 功耗与温度(NVML)", Theme.Bg), 14, 276);
            cmbNvmlMs = At(m, Ui.Combo(SecLabels(NvmlOpts, 2000), 110), 372, 274);
            Lb(m, "每次不到 0.1 ms,但加载 NVIDIA 的库会多占约 20 MB 内存;只对独显有效", 510, 279, Theme.Small, Theme.Dim);

            chkThermal = At(m, Ui.Chk("CPU 温度 · 占用 · 频率", Theme.Bg), 14, 314);
            cmbThermalMs = At(m, Ui.Combo(SecLabels(ThermalOpts, 1000), 110), 372, 312);
            Lb(m, "每次约 1.6 ms(热区 0.8 + 逐核心 0.8,实测);CPU 温度、整体占用与频率、「性能」页的逐核心数据都靠它;不需要管理员", 510, 317, Theme.Small, Theme.Dim);

            chkFans = At(m, Ui.Chk("风扇转速(ASUS 主板接口)", Theme.Bg), 14, 352);
            cmbFanMs = At(m, Ui.Combo(SecLabels(FanOpts, 2000), 110), 372, 350);
            Lb(m, "只读;读 ASUS 的 ACPI 接口(Armoury Crate 用的同一个),需要管理员权限,非管理员读不到", 510, 355, Theme.Small, Theme.Dim);

            chkIo = At(m, Ui.Chk("磁盘与网络吞吐", Theme.Bg), 14, 390);
            cmbIoMs = At(m, Ui.Combo(SecLabels(IoOpts, 2000), 110), 372, 388);
            Lb(m, "每次约 2 ms;只在概览的 I/O 板块或悬浮窗要显示磁盘/网络时才读;不需要管理员", 510, 393, Theme.Small, Theme.Dim);

            Lb(m, "进程表(泄漏 / 句柄 / 规则的数据来源)", 36, 431, Theme.Base, Theme.Main);
            cmbProcMs = At(m, Ui.Combo(SecLabels(ProcOpts, 5000), 110), 372, 426);
            Lb(m, "每次约 9 ms;打开「进程」页时自动加快到 2 秒。越慢,泄漏/跑飞判定和新规则生效越晚", 510, 431, Theme.Small, Theme.Dim);

            Lb(m, "托盘隐藏时的基础采样间隔", 36, 469, Theme.Base, Theme.Main);
            cmbHiddenMs = At(m, Ui.Combo(SecLabels(HiddenOpts, 3000), 110), 372, 464);
            Lb(m, "窗口和悬浮窗都关着时:不读显存、功耗、温度、风扇和磁盘网络,只保留内存采样。自动策略开着时建议不超过 10 秒", 510, 469, Theme.Small, Theme.Dim);

            lblSelfCost = Lb(m, "", 14, 526, Theme.Base, Theme.Main);
            Label note = Lb(m, "没勾选的项目完全不读取、不占资源;改动立即生效,不用重启。窗口和悬浮窗都不可见时,显存、功耗、温度、风扇和磁盘网络一律不读。隐藏的概览板块也不会更新。", 14, 554, Theme.Small, Theme.Dim);

            // 右边一栏的说明(x = 510)、档位说明:窗口窄时折成两行,对齐到所在那一行的中线,不再伸出卡片(最小窗口下有两条原来被切掉)。
            // 卡片高度跟着底部说明走(原来固定 594,比最小窗口能给的高 5 像素,下边框被切掉)
            List<Label> mDesc = new List<Label>(); List<int> mMid = new List<int>();
            foreach (Control k in m.Controls)
            {
                Label l = k as Label;
                if (l != null && l.Left == S(510) && l.Top > S(100)) { mDesc.Add(l); mMid.Add(l.Top + l.Height / 2); }
            }
            int presetMid = lblPresetNote.Top + lblPresetNote.Height / 2;
            foreach (Label l in mDesc) l.AutoSize = false;
            lblPresetNote.AutoSize = false; note.AutoSize = false;
            bool layingMon = false;
            Action layMon = delegate
            {
                if (layingMon || m.Width < 100) return;
                layingMon = true;
                try
                {
                    int w = Math.Max(S(120), m.Width - S(510) - S(14));
                    for (int i = 0; i < mDesc.Count; i++)
                    {
                        int h = mDesc[i].GetPreferredSize(new Size(w, 0)).Height;
                        mDesc[i].SetBounds(S(510), mMid[i] - h / 2, w, h);
                    }
                    int pw = Math.Max(S(120), m.Width - S(380) - S(14)), ph = lblPresetNote.GetPreferredSize(new Size(pw, 0)).Height;
                    lblPresetNote.SetBounds(S(380), presetMid - ph / 2, pw, ph);
                    int nw = m.Width - S(28), nh = note.GetPreferredSize(new Size(nw, 0)).Height;
                    note.SetBounds(S(14), S(554), nw, nh);
                    int mh = note.Bottom + S(14);
                    if (m.Height != mh) m.Height = mh;
                }
                finally { layingMon = false; }
            };
            m.Resize += delegate { layMon(); };
            lblPresetNote.TextChanged += delegate { layMon(); };

            Action<Action> chg = delegate(Action a) { if (syncing) return; a(); Config.Cur.Save(); AfterMonitorChange(); };
            segPreset.SelectedChanged += delegate
            {
                if (syncing || segPreset.SelectedIndex < 0) return;
                int p = segPreset.SelectedIndex;
                Config.Cur.ApplyPreset(p); Config.Cur.Save(); AfterMonitorChange();
                SetStatus("监看档位:" + PresetDesc[p]);
            };
            cmbInterval.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.SampleMs = BaseOpts[cmbInterval.SelectedIndex]; }); };
            chkGpu.CheckedChanged += delegate { chg(delegate { Config.Cur.ShowGpu = chkGpu.Checked; }); };
            chkVramTop.CheckedChanged += delegate { chg(delegate { Config.Cur.ShowVramTop = chkVramTop.Checked; }); };
            cmbVramMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.VramMs = VramOpts[cmbVramMs.SelectedIndex]; }); };
            chkPower.CheckedChanged += delegate { chg(delegate { Config.Cur.ShowPower = chkPower.Checked; }); };
            cmbPowerMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.PowerMs = PowerOpts[cmbPowerMs.SelectedIndex]; }); };
            chkNvml.CheckedChanged += delegate
            {
                chg(delegate { Config.Cur.UseNvml = chkNvml.Checked; });
                if (!syncing) SetStatus(chkNvml.Checked ? "GPU 功耗改由 NVML 读取,若功耗行里没有 GPU,说明这台机器没有可用的 nvml.dll。" : "已关闭 NVML:不再读取 GPU 功耗和温度。");
            };
            cmbNvmlMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.NvmlMs = NvmlOpts[cmbNvmlMs.SelectedIndex]; }); };
            chkThermal.CheckedChanged += delegate { chg(delegate { Config.Cur.ShowThermal = chkThermal.Checked; }); };
            cmbThermalMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.ThermalMs = ThermalOpts[cmbThermalMs.SelectedIndex]; }); };
            chkFans.CheckedChanged += delegate
            {
                chg(delegate { Config.Cur.ShowFans = chkFans.Checked; });
                if (!syncing && chkFans.Checked && !Sys.IsAdmin) SetStatus("风扇转速需要管理员权限:点右上角「受限模式 · 点击提权」后才读得到。");
            };
            cmbFanMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.FanMs = FanOpts[cmbFanMs.SelectedIndex]; }); };
            chkIo.CheckedChanged += delegate { chg(delegate { Config.Cur.ShowIo = chkIo.Checked; }); };
            cmbIoMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.IoMs = IoOpts[cmbIoMs.SelectedIndex]; }); };
            cmbProcMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.ProcMs = ProcOpts[cmbProcMs.SelectedIndex]; }); };
            cmbHiddenMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.HiddenMs = HiddenOpts[cmbHiddenMs.SelectedIndex]; }); };
            SyncMonitorControls();
            return host;
        }

        // 把控件显示成和配置一致(不写配置):勾选/间隔、哪些控件可用、当前吻合哪个档位
        void SyncMonitorControls()
        {
            if (segPreset == null) return;
            bool was = syncing; syncing = true;
            try
            {
                Config c = Config.Cur;
                cmbInterval.SelectedIndex = NearestIdx(BaseOpts, c.SampleMs);
                chkGpu.Checked = c.ShowGpu;
                chkVramTop.Checked = c.ShowVramTop; chkVramTop.Enabled = c.ShowGpu;
                cmbVramMs.SelectedIndex = NearestIdx(VramOpts, c.VramMs); cmbVramMs.Enabled = c.ShowGpu && c.ShowVramTop;
                chkPower.Checked = c.ShowPower;
                cmbPowerMs.SelectedIndex = NearestIdx(PowerOpts, c.PowerMs); cmbPowerMs.Enabled = c.ShowPower;
                chkNvml.Checked = c.UseNvml;
                cmbNvmlMs.SelectedIndex = NearestIdx(NvmlOpts, c.NvmlMs); cmbNvmlMs.Enabled = c.UseNvml;
                chkThermal.Checked = c.ShowThermal;
                cmbThermalMs.SelectedIndex = NearestIdx(ThermalOpts, c.ThermalMs); cmbThermalMs.Enabled = c.ShowThermal;
                chkFans.Checked = c.ShowFans;
                cmbFanMs.SelectedIndex = NearestIdx(FanOpts, c.FanMs); cmbFanMs.Enabled = c.ShowFans;
                chkIo.Checked = c.ShowIo;
                cmbIoMs.SelectedIndex = NearestIdx(IoOpts, c.IoMs); cmbIoMs.Enabled = c.ShowIo;
                cmbProcMs.SelectedIndex = NearestIdx(ProcOpts, c.ProcMs);
                cmbHiddenMs.SelectedIndex = NearestIdx(HiddenOpts, c.HiddenMs);
                int p = c.MatchPreset();
                segPreset.SelectedIndex = p;
                lblPresetNote.Text = p >= 0 ? PresetDesc[p] : "自定义:你单独调过下面的选项,不属于任何一个档位";
            }
            finally { syncing = was; }
        }

        void AfterMonitorChange()
        {
            SyncMonitorControls();
            Sampler.I.RefreshAll();      // 新间隔马上生效,慢项目立刻各读一次
            procStampSeen = -1;
        }

        // 本程序自己的 CPU / 内存占用(只在"监看与刷新"页可见时每 ≥2.5 秒算一次),让用户改完设置能立刻看到效果
        Process selfProc; TimeSpan selfCpu0; DateTime selfAt0 = DateTime.MinValue;
        void UpdateSelfCost()
        {
            if (pSetMonitor == null || !pSetMonitor.Visible || lblSelfCost == null) return;
            if (selfProc == null) selfProc = Process.GetCurrentProcess();
            selfProc.Refresh();
            DateTime now = DateTime.UtcNow; TimeSpan cpu = selfProc.TotalProcessorTime;
            if (selfAt0 == DateTime.MinValue) { selfAt0 = now; selfCpu0 = cpu; lblSelfCost.Text = "本程序现在:正在测量…"; return; }
            double dt = (now - selfAt0).TotalSeconds;
            if (dt < 2.5) return;
            double pct = 100.0 * (cpu - selfCpu0).TotalSeconds / dt;
            selfAt0 = now; selfCpu0 = cpu;
            lblSelfCost.Text = "本程序现在:CPU " + pct.ToString("0.0") + "%(单核口径)· 内存 " + (selfProc.WorkingSet64 / 1048576) + " MB(工作集)。正在看设置页,概览页的绘制不计在内。";
        }
        void UpdateLog()
        {
            List<LogEntry> ne = Log.Since(logSeq);
            if (ne.Count == 0) return;
            lvLog.BeginUpdate();
            foreach (LogEntry e in ne)
            {
                ListViewItem it = new ListViewItem(e.Time.ToString("MM-dd HH:mm:ss")); it.UseItemStyleForSubItems = false;
                Color lc = e.Level == "错误" ? Theme.Bad : (e.Level == "警告" ? Theme.Warn : Theme.Main);
                DarkList.SetCell(it, 0, it.Text, Theme.Dim);
                DarkList.SetCell(it, 1, e.Level, lc);
                DarkList.SetCell(it, 2, e.Text, lc);
                lvLog.Items.Insert(0, it);
                logSeq = e.Seq;
            }
            while (lvLog.Items.Count > 500) lvLog.Items.RemoveAt(lvLog.Items.Count - 1);
            lvLog.EndUpdate();
            lvLog.Sync();
        }
    }
}
