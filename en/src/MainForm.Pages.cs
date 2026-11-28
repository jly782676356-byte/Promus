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

        // Count text at the end of a list card's filter row: right-aligned at the end of the row if it fits; when the window is narrow and it doesn't fit, it moves to its own line below the filter row and the list moves down, so it no longer covers the input box and buttons
        static void PlaceCount(Control sec, Label count, Control rowEnd, Control list)
        {
            int x = sec.Width - S(14) - count.Width;
            bool inRow = x >= rowEnd.Right + S(12);
            count.Location = inRow ? new Point(x, S(40)) : new Point(Math.Max(S(14), x), S(70));
            int top = inRow ? S(70) : S(92);
            Rectangle r = new Rectangle(S(2), top, sec.Width - S(4), Math.Max(S(40), sec.Height - top - S(2)));
            if (list.Bounds != r) list.Bounds = r;
        }

        // ============================ Processes page ============================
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

            // ---- Left: filter + list ----
            Section left = Sec("PROCESSES|Click a header to sort · the small cup before a name = share of physical memory · memory in MB"); left.Margin = new Padding(0, 0, S(12), 0);
            tl.Controls.Add(left, 0, 0);
            Label lblFind = Lb(left, "Search", 14, 40, Theme.Small, Theme.Dim);
            txtFilter = At(left, Ui.Txt(170), 50, 36);
            Label lblMinWs = Lb(left, "Working set ≥", 238, 40, Theme.Small, Theme.Dim);
            nudMin = At(left, Ui.Num(0, 65536, 20, 66), 296, 36);
            Label lblMinMB = Lb(left, "MB", 366, 40, Theme.Small, Theme.Dim);
            chkLeak = At(left, Ui.Chk("Leaks only", Theme.Bg), 406, 37);
            btnSnap = At(left, Ui.Btn("Snapshots…", false, 92, 28), 530, 35);
            lblCount = Lb(left, "", 0, 40, Theme.Small, Theme.Dim);

            lvProc = new DarkList();
            string[] cols = { "Process", "PID", "Working set", "Private", "Commit", "Growth/min", "Faults/s", "CPU%", "Handles", "Handles/min", "VRAM", "Status" };
            int[] widths = { 130, 50, 90, 56, 60, 76, 60, 44, 58, 82, 50, 140 };      // English headers and status tags are wider ("Working set ▼", "Growth/min", "Handles/min", "Suspected leak · Rule")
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
                return Math.Min(1.0, Math.Sqrt((double)r.WS / m.Total * 4.0));   // Square-root scale: small processes stay visible
            };
            left.Controls.Add(lvProc);
            left.Resize += delegate
            {
                // When the window is narrow, the search box shrinks from 170 to at least 100 and the controls after it move left, so "Snapshots…" doesn't stick out of the card
                // English labels are wider than the Chinese ones (they used to run under the boxes): each control is placed after the real width of the one in front of it
                int fixedW = lblFind.Width + S(6) + S(14) + lblMinWs.Width + S(4) + nudMin.Width + S(4) + lblMinMB.Width + S(14) + chkLeak.Width + S(12) + btnSnap.Width + S(28);
                int tw = Math.Max(S(100), Math.Min(S(170), left.Width - fixedW));
                txtFilter.SetBounds(lblFind.Right + S(6), txtFilter.Top, tw, txtFilter.Height);
                lblMinWs.Left = txtFilter.Right + S(14); nudMin.Left = lblMinWs.Right + S(4); lblMinMB.Left = nudMin.Right + S(4);
                chkLeak.Left = lblMinMB.Right + S(14); btnSnap.Left = chkLeak.Right + S(12);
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

            // ---- Right: resource allocation ----
            Section d = Sec("ALLOCATE|Resource allocation"); d.Margin = new Padding(0);
            tl.Controls.Add(d, 1, 0);
            lblName = Lb(d, "Select a process on the left", 14, 36, Theme.Bold, Theme.Main);
            lblPath = Lb(d, "", 14, 62, Theme.Small, Theme.Dim);
            lblPath.AutoSize = false; lblPath.Size = new Size(S(322), S(32)); lblPath.AutoEllipsis = true;
            lblStats = Lb(d, "", 14, 98, Theme.Small, Theme.Main);
            lblStats.AutoSize = false; lblStats.Size = new Size(S(322), S(34));
            lblFlags = Lb(d, "", 14, 136, Theme.Small, Theme.Dim);
            lblFlags.AutoSize = false; lblFlags.Size = new Size(S(322), S(18));

            Lb(d, "Memory priority", 14, 170, Theme.Base, Theme.Main);
            cmbMem = At(d, Ui.Combo(ProcCtl.MemPrioNames, 192), 122, 166);
            Lb(d, "CPU priority", 14, 200, Theme.Base, Theme.Main);
            cmbPri = At(d, Ui.Combo(ProcCtl.PriNames, 192), 122, 196); cmbPri.SelectedIndex = 2;
            Lb(d, "Efficiency mode", 14, 230, Theme.Base, Theme.Main);
            cmbEco = At(d, Ui.Combo(ProcCtl.EcoNames, 192), 122, 226);
            Lb(d, "I/O priority", 14, 260, Theme.Base, Theme.Main);
            cmbIo = At(d, Ui.Combo(ProcCtl.IoNames, 192), 122, 256); cmbIo.SelectedIndex = 2;
            Lb(d, "CPU affinity", 14, 290, Theme.Base, Theme.Main);
            string[] affItems = new string[5]; Array.Copy(ProcCtl.AffLabels(), affItems, 4); affItems[4] = "Custom (unchanged)";
            cmbAff = At(d, Ui.Combo(affItems, 192), 122, 286);
            chkWs = At(d, Ui.Chk("Limit working set", Theme.Bg), 14, 322);
            nudWs = At(d, Ui.Num(16, 262144, 1024, 84), 122, 350);
            Lb(d, "MB", 212, 354, Theme.Small, Theme.Dim);
            cmbWsKind = At(d, Ui.Combo(new string[] { "Soft (safe)", "Hard (risky)" }, 106), 236, 350);

            btnApply = At(d, Ui.Btn("Apply settings", true, 156, 32), 14, 394);
            btnTrim = At(d, Ui.Btn("Trim now", false, 156, 32), 178, 394);
            btnDemote = At(d, Ui.Btn("Demote to background", false, 156, 32), 14, 432);
            btnRestore = At(d, Ui.Btn("Restore defaults", false, 156, 32), 178, 432);
            btnRule = At(d, Ui.Btn("Save as rule", false, 156, 32), 14, 470);
            btnProtect = At(d, Ui.Btn("Add to protected list", false, 156, 32), 178, 470);
            btnKill = At(d, Ui.Btn("End process", false, 320, 32), 14, 508); btnKill.Danger = true;
            lblMsg = Lb(d, "", 14, 552, Theme.Small, Theme.Dim);
            lblMsg.AutoSize = false; lblMsg.Size = new Size(S(322), S(56));

            btnApply.Click += delegate { DoApply(); };
            btnTrim.Click += delegate { DoTrim(); };
            btnDemote.Click += delegate { DoOnSelected("Demote", delegate(ProcRow r) { return ProcCtl.Demote(r.Pid); }); };
            btnRestore.Click += delegate { DoOnSelected("Restore defaults", delegate(ProcRow r) { return ProcCtl.Restore(r.Pid); }); LoadDetail(true); };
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
            if (r.Foreground) p.Add("Foreground");
            if (r.Leak) p.Add("Suspected leak");
            if (r.HandleLeak) p.Add("Handle leak"); else if (r.HandleHog) p.Add("Too many handles");
            if (r.BusySecs >= 300 && !r.Foreground) p.Add("Pegged " + Watch.Dur(r.BusySecs));
            if (r.Delta60 >= 512L * 1048576L) p.Add("60s " + Fmt.Signed(r.Delta60));
            if (r.Name == "Memory Compression") p.Add("Compressed memory");
            else if (Protect.IsCritical(r.Name)) p.Add("System-critical");
            else if (r.Protected) p.Add("Protected");
            else if (r.UiSensitive) p.Add("UI-sensitive");
            if (r.IsGame) p.Add("Game");
            if (r.HasRule) p.Add("Rule");
            if (r.IdleSecs >= 60) p.Add("Idle " + (r.IdleSecs >= 3600 ? ((int)(r.IdleSecs / 3600)) + "h" : ((int)(r.IdleSecs / 60)) + "m"));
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
            // The system "GPU process memory" counter charges shared surfaces to every process that opens them (very visible for the desktop compositor dwm), so it can exceed the card's total: cap it and add a "+"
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
            lblCount.Text = shown + " / " + rows.Count + " processes" + (leaks > 0 ? " · suspected leaks: " + leaks : "");
            PlaceCount(lblCount.Parent, lblCount, btnSnap, lvProc);

            if (lvProc.SelectedItems.Count > 0) { selRow = (ProcRow)lvProc.SelectedItems[0].Tag; LoadDetail(false); }
        }
        void OnProcSelect()
        {
            if (lvProc.SelectedItems.Count == 0) { selRow = null; lblName.Text = "Select a process on the left"; lblPath.Text = ""; lblStats.Text = ""; lblFlags.Text = ""; SetDetailEnabled(false); return; }
            selRow = (ProcRow)lvProc.SelectedItems[0].Tag;
            lblMsg.Text = "";
            LoadDetail(true);
        }

        void LoadDetail(bool full)
        {
            ProcRow r = selRow;
            if (r == null) return;
            lblName.Text = r.Name + "  ·  PID " + r.Pid;
            lblStats.Text = "Working set " + Fmt.Bytes(r.WS) + " (private " + Fmt.Bytes(r.PrivWS) + ") · Commit " + Fmt.Bytes(r.Commit) + "\nPeak " + Fmt.Bytes(r.PeakWS)
                + " · Threads " + r.Threads + " · Handles " + r.Handles.ToString("N0") + (r.VramBytes > 0 ? " · VRAM " + Fmt.Bytes(r.VramBytes) : "");
            lblFlags.Text = StatusText(r);
            if (!full) return;
            bool critical = Protect.IsCritical(r.Name);
            SetDetailEnabled(!critical);
            lblPath.Text = ProcCtl.ImagePath(r.Pid);
            if (critical) { lblMsg.Text = "This is a kernel/security-critical process. To keep the system stable, it cannot be changed or ended."; return; }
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
            Say(what + " " + r.Name + " #" + r.Pid + ": " + res);
        }

        void DoApply()
        {
            ProcRow r = selRow; if (r == null) return;
            StringBuilder sb = new StringBuilder(); string e;
            int mem = 5 - cmbMem.SelectedIndex;
            sb.Append(ProcCtl.SetMemPrio(r.Pid, mem, out e) ? "Memory priority → " + mem + " " : "Memory priority failed (" + e + ") ");
            sb.Append(ProcCtl.SetPriIndex(r.Pid, cmbPri.SelectedIndex, out e) ? "CPU priority → " + ProcCtl.PriNames[cmbPri.SelectedIndex] + " " : "CPU priority failed (" + e + ") ");
            sb.Append(ProcCtl.SetEco(r.Pid, cmbEco.SelectedIndex, out e) ? "Efficiency mode → " + ProcCtl.EcoNames[cmbEco.SelectedIndex] + " " : "Efficiency mode failed (" + e + ") ");
            sb.Append(ProcCtl.SetIoPrio(r.Pid, cmbIo.SelectedIndex, out e) ? "I/O priority → " + ProcCtl.IoNames[cmbIo.SelectedIndex] + " " : "I/O priority failed (" + e + ") ");
            if (cmbAff.SelectedIndex <= 3)
                sb.Append(ProcCtl.SetAffinity(r.Pid, cmbAff.SelectedIndex, out e) ? "CPU affinity → " + ProcCtl.AffLabels()[cmbAff.SelectedIndex] + " " : "CPU affinity failed (" + e + ") ");
            if (chkWs.Checked)
            {
                bool hard = cmbWsKind.SelectedIndex == 1;
                if (hard && MessageBox.Show(this, "A hard limit forces this process's physical memory down to " + nudWs.Value + " MB; pages above it are paged out.\nIf the process really needs more memory, it will page heavily and stutter.\n\nUse a hard limit?", "Confirm hard limit",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { sb.Append("(hard limit cancelled)"); }
                else sb.Append(ProcCtl.SetWsMax(r.Pid, (ulong)nudWs.Value * 1048576UL, hard, out e) ? "Working set" + (hard ? " hard" : " soft") + " limit → " + nudWs.Value + "MB " : "Working set limit failed (" + e + ") ");
            }
            else
            {
                ulong mn, mx; uint fl;
                if (ProcCtl.GetWsLimit(r.Pid, out mn, out mx, out fl) && (mx > (4UL << 20) || (fl & 0x5) != 0))
                    sb.Append(ProcCtl.ClearWsLimit(r.Pid, out e) ? "Working set limit removed " : "Removing the limit failed (" + e + ") ");
            }
            Say("Apply " + r.Name + " #" + r.Pid + ": " + sb.ToString().TrimEnd());
        }

        void DoTrim()
        {
            ProcRow r = selRow; if (r == null) return;
            long f = ProcCtl.Trim(r.Pid);
            Say(f >= 0 ? "Trimmed " + r.Name + " #" + r.Pid + ", working set down by about " + Fmt.Bytes((ulong)f) : "Trim " + r.Name + " failed (insufficient rights?)");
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
            rule.IoPrio = cmbIo.SelectedIndex == 2 ? 0 : cmbIo.SelectedIndex + 1;                      // Default "Normal" counts as no change
            rule.Affinity = (cmbAff.SelectedIndex == 0 || cmbAff.SelectedIndex == 4) ? 0 : cmbAff.SelectedIndex + 1;   // Default "All" / custom counts as no change
            if (rule.MemPrio == 0 && rule.PriClass == 0 && rule.Eco == 0 && rule.WsMaxMB == 0 && rule.IoPrio == 0 && rule.Affinity == 0)
            {
                Say("Everything is at its default, so there is no rule to save. First change the settings you want to keep above, then click 'Save as rule'.");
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
            Say("Rule saved: from now on, every time " + r.Name + " starts, these settings are applied automatically (edit them in 'Settings → Rules & lists').");
        }

        void DoProtect()
        {
            ProcRow r = selRow; if (r == null) return;
            List<string> l = Config.SplitNames(Config.Cur.ProtectText);
            if (!l.Contains(r.Name)) l.Add(r.Name);
            Config.Cur.ProtectText = string.Join("\r\n", l.ToArray());
            Config.Cur.RebuildSets(); Config.Cur.Save();
            if (txtProtect != null) txtProtect.Text = Config.Cur.ProtectText;
            Say(r.Name + " added to the protected list: auto cleanup and rules will no longer trim it.");
        }

        void DoKill()
        {
            ProcRow r = selRow; if (r == null) return;
            // Processes outside the current sign-in session (system services, other users' programs) get an extra warning: as administrator they can be ended, and ending some of them makes Windows restart
            string extra = r.Session != Sys.SessionId
                ? "\n\nNote: it is not in your current sign-in session (a system service or another user's program). Ending a system service can break networking, sound, printing and other features; some (for example an svchost.exe hosting RPC / DCOM) make Windows restart."
                : "";
            if (MessageBox.Show(this, "End process " + r.Name + " (PID " + r.Pid + ")?\n\nAny unsaved data in this process will be lost." + extra, "End process",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            string e;
            if (ProcCtl.Kill(r.Pid, r.CreateTime, out e)) Say("Ended " + r.Name + " #" + r.Pid);
            else Say("End " + r.Name + " failed: " + e);
            Sampler.I.Poke();
        }

        // ============================ Cleanup page ============================
        InkCheck[] chkOps;
        InkButton btnRunSel;
        DarkList lvRes;
        Label lblOps, lblAutoStatus;
        Section resCard;
        string resTitle = "RESULT|Last cleanup result";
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
            // When the window is short (the default 1200×800 is already too short), scroll the whole page instead of squashing "last cleanup result" and cutting it in half:
            // the content needs at least top margin + action card 428 + gap + result card 268 (table 188 + two lines of notes) + bottom margin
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

            // ---- Actions card ----
            Section ops = Sec("ACTIONS|Cheapest first; run order: trim → write back → drop caches"); ops.Margin = new Padding(0, 0, 0, S(12));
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
            InkButton b1 = At(ops, Ui.Btn("Gentle", false, 72, 30), 14, 382);
            InkButton b2 = At(ops, Ui.Btn("Standard", false, 72, 30), 92, 382);
            InkButton b3 = At(ops, Ui.Btn("Deep", false, 72, 30), 170, 382);
            btnRunSel = Ui.Btn("Run selected now", true, 150, 30); ops.Controls.Add(btnRunSel);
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

            // ---- Result card ----
            resCard = Sec(resTitle); resCard.Margin = new Padding(0);
            lc.Controls.Add(resCard, 0, 1);
            lvRes = new DarkList();
            string[] rc2 = { "Item", "Before", "After", "Change" };
            int[] rw = { 130, 100, 100, 110 };
            for (int i = 0; i < 4; i++)
            {
                ColumnHeader h = new ColumnHeader(); h.Text = rc2[i]; h.Width = S(rw[i]);
                if (i > 0) h.TextAlign = HorizontalAlignment.Right;
                lvRes.Columns.Add(h);
            }
            foreach (string nm in new string[] { "Available", "In use", "Standby (cache)", "Modified", "Free", "Committed" })
            {
                ListViewItem ph = new ListViewItem(nm); ph.UseItemStyleForSubItems = false;
                DarkList.SetCell(ph, 0, nm, Theme.Main);
                DarkList.SetCell(ph, 1, "—", Theme.Dim); DarkList.SetCell(ph, 2, "—", Theme.Dim); DarkList.SetCell(ph, 3, "—", Theme.Dim);
                lvRes.Items.Add(ph);
            }
            lblOps = Ui.L("No cleanup has run yet. Click 'Smart clean' at the top right, or tick actions above and run them.", Theme.Small, Theme.Dim, Theme.Bg);
            lblOps.AutoSize = false;
            resCard.Controls.Add(lvRes); resCard.Controls.Add(lblOps);
            resCard.Resize += delegate
            {
                // The table stays inside the card (if the card gets even shorter, the table gets its own scroll bar instead of cutting a row in half); the note text follows below the table
                lvRes.SetBounds(S(2), S(32), resCard.Width - S(4), Math.Min(S(188), Math.Max(S(60), resCard.Height - S(34))));
                int oy = lvRes.Bottom + S(6);
                lblOps.SetBounds(S(14), oy, resCard.Width - S(28), Math.Max(S(20), resCard.Height - oy - S(8)));
            };

            // ---- Auto policy card ----
            Section au = Sec("AUTO|Auto policy"); au.Margin = new Padding(0);
            tl.Controls.Add(au, 1, 0);
            Config c = Config.Cur;
            chkAuto = At(au, Ui.Chk("Enable auto policy (off by default)", Theme.Bg), 14, 36); chkAuto.Font = Theme.Bold;
            lblAutoStatus = Lb(au, "", 14, 66, Theme.Small, Theme.Dim);
            lblAutoStatus.AutoSize = false; lblAutoStatus.Size = new Size(S(380), S(18)); lblAutoStatus.AutoEllipsis = true;
            Lb(au, "Available memory below", 14, 102, Theme.Base, Theme.Main); nudAvail = At(au, Ui.Num(1, 60, c.AutoAvailPct, 70), 200, 98); Lb(au, "% → clean up", 278, 102, Theme.Small, Theme.Dim);
            Lb(au, "Committed above", 14, 134, Theme.Base, Theme.Main); nudCommit = At(au, Ui.Num(50, 99, c.AutoCommitPct, 70), 200, 130); Lb(au, "% of limit → alert only", 278, 134, Theme.Small, Theme.Dim);
            Lb(au, "Condition must last", 14, 166, Theme.Base, Theme.Main); nudHold = At(au, Ui.Num(3, 600, c.AutoHoldSec, 70), 200, 162); Lb(au, "s (filters brief spikes)", 278, 166, Theme.Small, Theme.Dim);
            Lb(au, "Gap between cleanups ≥", 14, 198, Theme.Base, Theme.Main); nudCool = At(au, Ui.Num(30, 7200, c.AutoCooldownSec, 70), 200, 194); Lb(au, "s (cooldown)", 278, 198, Theme.Small, Theme.Dim);
            Lb(au, "Auto cleanup level", 14, 230, Theme.Base, Theme.Main); cmbProfile = At(au, Ui.Combo(new string[] { "Gentle", "Standard", "Deep" }, 100), 200, 226); cmbProfile.SelectedIndex = c.AutoProfile;
            Lb(au, "Trim only working sets ≥", 14, 262, Theme.Base, Theme.Main); nudTrimMin = At(au, Ui.Num(10, 8192, c.TrimMinMB, 70), 200, 258); Lb(au, "MB (idle processes only)", 278, 262, Theme.Small, Theme.Dim);
            Lb(au, "Trim budget per run", 14, 294, Theme.Base, Theme.Main); nudBudget = At(au, Ui.Num(128, 65536, c.TrimBudgetMB, 70), 200, 290); Lb(au, "MB (avoids write bursts)", 278, 294, Theme.Small, Theme.Dim);
            chkGuard = At(au, Ui.Chk("Game guard: no auto cleanup in full-screen apps/games", Theme.Bg), 14, 332);
            chkNotify = At(au, Ui.Chk("Tray notification on auto cleanup / alerts", Theme.Bg), 14, 362);
            Label note = Lb(au, "Principle: the auto policy only acts when physical memory is truly short. A high commit charge can't be fixed by cleaning, so then it only alerts. While game guard is active, even critical memory only gets the gentlest background trim.", 14, 402, Theme.Small, Theme.Dim);
            note.AutoSize = false; note.Size = new Size(S(380), S(80));
            au.Resize += delegate { lblAutoStatus.Width = au.Width - S(28); note.Width = au.Width - S(28); };

            chkGuard.Checked = c.GameGuard; chkNotify.Checked = c.NotifyAuto; chkAuto.Checked = c.AutoEnabled;
            chkAuto.CheckedChanged += delegate { if (syncing) return; Config.Cur.AutoEnabled = chkAuto.Checked; Config.Cur.Save(); SetStatus("Auto policy: " + (chkAuto.Checked ? "On" : "Off")); };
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
            if (l.Count == 0) { SetStatus("Tick at least one cleanup action."); return; }
            if (l.Contains(CleanOp.EmptyAll) || l.Contains(CleanOp.StandbyAll))
            {
                string warn = (l.Contains(CleanOp.EmptyAll) ? "'Empty all process working sets' makes the programs in use page back in all at once; this can stutter for 1–2 seconds.\n" : "")
                    + (l.Contains(CleanOp.StandbyAll) ? "'Clear entire standby list' drops the file cache; disk reads and app launches will be slower for a while.\n" : "")
                    + (Sampler.I.Latest == null ? "\n" : "\nMemory pressure: " + Sampler.I.Latest.LevelText + " (available " + Fmt.Bytes(Sampler.I.Latest.Avail) + "). ") + "Continue anyway?";
                if (MessageBox.Show(this, warn, "Confirm costly actions", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            RunClean(l, "Manual/Custom");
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
            lblAutoStatus.Text = "Status: " + Auto.Status;
            if (chkAuto.Checked != Config.Cur.AutoEnabled) SyncAutoUi();
            btnRunSel.Enabled = !Cleaner.Busy;
        }

        void AddResRow(string name, ulong b, ulong a, int goodWhen)   // goodWhen: 1 = an increase is good, -1 = a decrease is good, 0 = neutral
        {
            long d = (long)a - (long)b;
            ListViewItem it = new ListViewItem(name);
            it.UseItemStyleForSubItems = false;
            DarkList.SetCell(it, 0, name, Theme.Main);
            DarkList.SetCell(it, 1, Fmt.Bytes(b), Theme.Dim);
            DarkList.SetCell(it, 2, Fmt.Bytes(a), Theme.Main);
            bool tiny = Math.Abs(d) < 64L * 1048576;   // Under 64MB is normal system noise: not colored
            Color c = tiny || goodWhen == 0 ? Theme.Dim : ((d > 0) == (goodWhen > 0) ? Theme.Main : Theme.Warn);
            DarkList.SetCell(it, 3, tiny ? "—" : Fmt.Signed(d), c);
            lvRes.Items.Add(it);
        }

        void ShowReport(CleanReport r)
        {
            resCard.Title = "RESULT|" + r.Source + " · " + r.Time.ToString("HH:mm:ss") + " · took " + r.TotalMs + "ms";
            lvRes.BeginUpdate();
            lvRes.Items.Clear();
            MemSnap b = r.Before, a = r.After;
            AddResRow("Available", b.Avail, a.Avail, 1);
            AddResRow("In use", b.InUse, a.InUse, -1);
            AddResRow("Standby (cache)", b.Standby, a.Standby, 0);
            AddResRow("Modified", b.Modified, a.Modified, -1);
            AddResRow("Free", b.Free, a.Free, 1);
            AddResRow("Committed", b.CommitTotal, a.CommitTotal, -1);
            lvRes.EndUpdate();
            lvRes.Sync();
            StringBuilder sb = new StringBuilder();
            foreach (OpResult o in r.Ops)
                sb.AppendLine((o.Ok ? "✓ " : (o.Skipped ? "– " : "✗ ")) + Cleaner.OpName(o.Op) + " (" + o.Ms + " ms): " + o.Msg);
            if (a.Modified > b.Modified + 512UL * 1048576UL)
                sb.AppendLine("Note: the modified page list grew by " + Fmt.Bytes(a.Modified - b.Modified) + "; these are trimmed dirty pages being written to the page file, and they turn into available memory once written.");
            lblOps.Text = sb.ToString().TrimEnd();
        }

        // ============================ Rules page ============================
        DarkList lvRules;
        TextBox txtRName, txtProtect, txtGames;
        DarkCombo cmbRMem, cmbRPri, cmbREco, cmbRIo, cmbRAff;
        NumericUpDown nudRWs, nudRTrim;
        InkCheck chkRHard, chkRulesOn;
        static readonly string[] MemChoices = { "No change", "5 Normal", "4 Below normal", "3 Medium", "2 Low", "1 Very low" };
        static readonly string[] PriChoices = { "No change", "Idle", "Below normal", "Normal", "Above normal", "High" };
        static readonly string[] EcoChoices = { "No change", "On", "Off", "System default" };
        static readonly string[] IoChoices = { "No change", "Very low", "Low", "Normal" };
        static readonly string[] AffChoices = { "No change", "All", "First half", "Second half", "One thread per core" };

        Panel BuildRulesPage()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg;
            TableLayoutPanel tl = new TableLayoutPanel();
            tl.Dock = DockStyle.Fill; tl.ColumnCount = 2; tl.RowCount = 1; tl.BackColor = Theme.Bg;
            tl.Padding = new Padding(S(16), S(10), S(16), S(12));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            page.Controls.Add(tl);

            Section lc = Sec("RULES|Resource allocation per process name, applied permanently"); lc.Margin = new Padding(0, 0, S(12), 0);
            tl.Controls.Add(lc, 0, 0);
            lvRules = new DarkList();
            string[] cn = { "Process", "Memory priority", "CPU priority", "Working set limit", "Efficiency mode", "Trim above", "I/O", "CPU affinity" };
            int[] cw = { 150, 100, 104, 112, 106, 86, 70, 140 };      // English headers and values are wider
            for (int i = 0; i < cn.Length; i++) { ColumnHeader h = new ColumnHeader(); h.Text = cn[i]; h.Width = S(cw[i]); lvRules.Columns.Add(h); }
            lvRules.EmptyText = "No rules yet.\nSelect a process on the 'Processes' page, adjust it and click 'Save as rule', or add one manually below.";
            lc.Controls.Add(lvRules);

            Panel ed = new Panel(); ed.BackColor = Theme.Bg; lc.Controls.Add(ed);
            Label lRName = Lb(ed, "Process", 12, 14, Theme.Base, Theme.Main); txtRName = At(ed, Ui.Txt(150), 66, 11);
            Label lRMem = Lb(ed, "Memory priority", 250, 14, Theme.Base, Theme.Main); cmbRMem = At(ed, Ui.Combo(MemChoices, 128), 334, 10);
            Label lRPri = Lb(ed, "CPU priority", 436, 14, Theme.Base, Theme.Main); cmbRPri = At(ed, Ui.Combo(PriChoices, 120), 518, 10);
            Label lREco = Lb(ed, "Efficiency mode", 12, 54, Theme.Base, Theme.Main); cmbREco = At(ed, Ui.Combo(EcoChoices, 122), 80, 50);
            Label lRWs = Lb(ed, "Working set limit", 200, 54, Theme.Base, Theme.Main); nudRWs = At(ed, Ui.Num(0, 262144, 0, 80), 280, 50); Label lRWsMB = Lb(ed, "MB", 364, 55, Theme.Small, Theme.Dim);
            chkRHard = At(ed, Ui.Chk("Hard limit", Theme.Bg), 398, 52);
            Label lRTrim = Lb(ed, "Trim above", 486, 54, Theme.Base, Theme.Main); nudRTrim = At(ed, Ui.Num(0, 262144, 0, 74), 556, 50); Label lRTrimMB = Lb(ed, "MB", 634, 55, Theme.Small, Theme.Dim);
            Label lRIo = Lb(ed, "I/O priority", 12, 94, Theme.Base, Theme.Main); cmbRIo = At(ed, Ui.Combo(IoChoices, 100), 92, 90);
            Label lRAff = Lb(ed, "CPU affinity", 200, 94, Theme.Base, Theme.Main); cmbRAff = At(ed, Ui.Combo(AffChoices, 156), 262, 90);
            Label hint = Lb(ed, "'No change' / 0 = leave that item alone. A rule is applied once when the process starts (or is first seen); 'Trim above' only runs while the process is in the background and idle, at most every 2 minutes. Built-in protected system processes are never touched by rules.", 12, 132, Theme.Small, Theme.Dim);
            hint.AutoSize = false; hint.Size = new Size(S(640), S(34));
            InkButton bAdd = At(ed, Ui.Btn("Add / update", true, 120, 30), 12, 172);
            InkButton bDel = At(ed, Ui.Btn("Delete selected", false, 110, 30), 142, 172);
            lc.Resize += delegate
            {
                // English labels and drop-down texts are wider than the Chinese ones: every row is laid out from the controls' real widths
                // (label, 6 px, box; 16 px to the next group); a group that doesn't fit moves to the next row, and the editor grows by as many rows
                // as that takes (three at 1200 wide, four at the minimum window), with the list above getting shorter
                int ew = lc.Width - S(4), x = S(12), row = 0;
                Control[][] groups = {
                    new Control[] { lRName, txtRName }, new Control[] { lRMem, cmbRMem }, new Control[] { lRPri, cmbRPri },
                    new Control[] { lREco, cmbREco }, new Control[] { lRWs, nudRWs, lRWsMB, chkRHard },
                    new Control[] { lRIo, cmbRIo }, new Control[] { lRAff, cmbRAff }, new Control[] { lRTrim, nudRTrim, lRTrimMB } };
                foreach (Control[] grp in groups)
                {
                    int gw = 0;
                    for (int k = 0; k < grp.Length; k++) gw += (k == 0 ? 0 : (k == 1 ? S(6) : (grp[k] is InkCheck ? S(12) : S(4)))) + grp[k].Width;
                    if (x > S(12) && x + gw > ew - S(8)) { row++; x = S(12); }
                    int y = S(10) + row * S(40);
                    for (int k = 0; k < grp.Length; k++)
                    {
                        Control c = grp[k];
                        if (k > 0) x += k == 1 ? S(6) : (c is InkCheck ? S(12) : S(4));
                        int dy = c == lRWsMB || c == lRTrimMB ? S(5) : (c is Label ? S(4) : (c is InkCheck ? S(2) : (c is TextBox ? S(1) : 0)));
                        c.Location = new Point(x, y + dy);
                        x += c.Width;
                    }
                    x += S(16);
                }
                int hw = ew - S(24);
                hint.SetBounds(S(12), S(10) + (row + 1) * S(40) + S(2), hw, hint.GetPreferredSize(new Size(hw, 0)).Height);
                bAdd.Top = bDel.Top = hint.Bottom + S(6);
                int eh = bAdd.Bottom + S(8);
                ed.SetBounds(S(2), lc.Height - eh - S(2), ew, eh);
                lvRules.SetBounds(S(2), S(32), ew, Math.Max(S(60), lc.Height - S(32) - eh - S(4)));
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

            Section rc = Sec("LISTS|Lists and switches"); rc.Margin = new Padding(0);
            tl.Controls.Add(rc, 1, 0);
            chkRulesOn = At(rc, Ui.Chk("Enable the rules engine (applies to new processes)", Theme.Bg), 14, 36);
            chkRulesOn.Checked = Config.Cur.RulesEnabled;
            chkRulesOn.CheckedChanged += delegate { Config.Cur.RulesEnabled = chkRulesOn.Checked; Config.Cur.Save(); };
            Lb(rc, "Protected list — skipped by auto cleanup and rules (one per line)", 14, 72, Theme.Small, Theme.Dim);
            txtProtect = At(rc, Ui.Txt(300), 14, 94); txtProtect.Multiline = true; txtProtect.ScrollBars = ScrollBars.Vertical; txtProtect.Height = S(120); txtProtect.Text = Config.Cur.ProtectText.Replace(",", "\r\n"); Ui.ScrollTheme(txtProtect);
            Lb(rc, "Game list — auto policy pauses while one is in front (one per line)", 14, 226, Theme.Small, Theme.Dim);
            txtGames = At(rc, Ui.Txt(300), 14, 248); txtGames.Multiline = true; txtGames.ScrollBars = ScrollBars.Vertical; txtGames.Height = S(120); txtGames.Text = Config.Cur.GamesText.Replace(",", "\r\n"); Ui.ScrollTheme(txtGames);
            InkButton bSave = At(rc, Ui.Btn("Save list", true, 110, 30), 14, 380);
            Label bi = Lb(rc, "Always protected (built in, cannot be changed): System, Registry, Memory Compression, csrss, wininit, services, lsass, winlogon, dwm, audiodg, etc.\nUI-sensitive (always skipped by automatic trims): explorer, sihost, ctfmon, StartMenuExperienceHost, SearchHost, etc. — trimming them makes the UI hitch.", 14, 424, Theme.Small, Theme.Dim);
            bi.AutoSize = false; bi.Size = new Size(S(300), S(110));
            rc.Resize += delegate { txtProtect.Width = rc.Width - S(28); txtGames.Width = rc.Width - S(28); bi.Width = rc.Width - S(28); };
            bSave.Click += delegate
            {
                Config.Cur.ProtectText = string.Join(",", Config.SplitNames(txtProtect.Text).ToArray());
                Config.Cur.GamesText = string.Join(",", Config.SplitNames(txtGames.Text).ToArray());
                Config.Cur.RebuildSets(); Config.Cur.Save();
                txtProtect.Text = Config.Cur.ProtectText.Replace(",", "\r\n"); txtGames.Text = Config.Cur.GamesText.Replace(",", "\r\n");
                SetStatus("Lists saved (process names are case-insensitive; .exe is added if omitted).");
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
                DarkList.SetCell(it, 3, r.WsMaxMB == 0 ? "—" : r.WsMaxMB + " MB " + (r.WsHard ? "(hard)" : "(soft)"), r.WsMaxMB == 0 ? Theme.Dim : (r.WsHard ? Theme.Warn : Theme.Main));
                DarkList.SetCell(it, 4, r.Eco == 0 ? "—" : EcoChoices[r.Eco], r.Eco == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 5, r.TrimOverMB == 0 ? "—" : r.TrimOverMB + " MB", r.TrimOverMB == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 6, r.IoPrio == 0 ? "—" : IoChoices[r.IoPrio], r.IoPrio == 0 ? Theme.Dim : Theme.Main);
                DarkList.SetCell(it, 7, r.Affinity == 0 ? "—" : AffChoices[r.Affinity], r.Affinity == 0 ? Theme.Dim : Theme.Main);
                lvRules.Items.Add(it);
            }
            lvRules.EndUpdate();
            lvRules.Sync();
        }

        // A rule with a working set hard limit: from now on this program is forcibly limited every time it starts, so confirm once (the Processes page's "Apply settings" also asks when a hard limit is used)
        bool ConfirmHardRule(string name, int mb)
        {
            return MessageBox.Show(this, "This rule sets a working set hard limit (" + mb + " MB): from now on, every time " + name + " starts it is forced to stay within this size, and pages above it are paged out.\nIf it really needs more memory, it will page heavily and stutter.\n\nSave this rule?", "Confirm hard-limit rule",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        void DoRuleAdd()
        {
            string name = Config.NormName(txtRName.Text);
            if (name.Length == 0) { SetStatus("Enter a process name, e.g. chrome.exe."); return; }
            if (Protect.IsCritical(name)) { SetStatus(name + " is a system-critical process; rules are not allowed for it."); return; }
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
            SetStatus("Rule saved: " + name);
        }

        void DoRuleDel()
        {
            if (lvRules.SelectedItems.Count == 0) { SetStatus("Select a rule in the list first."); return; }
            ProcRule r = (ProcRule)lvRules.SelectedItems[0].Tag;
            lock (Config.Cur.Gate) { Config.Cur.Rules.Remove(r); }
            Config.Cur.Save(); RefreshRulesList();
            SetStatus("Rule deleted: " + r.Name + " (processes it already changed keep those changes until they restart or you click 'Restore defaults' on the 'Processes' page)");
        }

        // ============================ Settings page ============================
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
            // "General": four cards (General / Appearance / mini window / Log); when the window is short the whole page scrolls
            pSetGeneral = new Panel(); pSetGeneral.Dock = DockStyle.Fill; pSetGeneral.BackColor = Theme.Bg; pSetGeneral.AutoScroll = true;
            Ui.ScrollTheme(pSetGeneral);
            pSetMonitor = BuildMonitorPanel(); pSetMonitor.Visible = false;
            // Tab strip at the top: General / Monitoring / Rules & lists (add the fill panels first, then the top-docked strip, same order as the main window frame)
            Panel tabBar = new Panel(); tabBar.Dock = DockStyle.Top; tabBar.Height = S(46); tabBar.BackColor = Theme.Bg; setTabBar = tabBar;
            segSet = new Segmented(new string[] { "General", "Monitoring", "Rules & lists" }, 16); segSet.Location = new Point(S(16), S(10));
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

            // ---- General ----
            Section g = new Section(); g.Title = "GENERAL|General"; secGeneral = g;
            Config c = Config.Cur;
            chkTray = At(g, Ui.Chk("Minimize to the tray when the window is closed (keeps monitoring)", Theme.Bg), 14, 38); chkTray.Checked = c.CloseToTray;
            chkElev = At(g, Ui.Chk("Ask for administrator rights at startup (recommended)", Theme.Bg), 14, 66); chkElev.Checked = c.AutoElevate;
            chkStartup = At(g, Ui.Chk("Start automatically after sign-in (highest privileges, scheduled task; elevate first)", Theme.Bg), 14, 94); chkStartup.Checked = c.StartWithWindows;
            chkHotkeys = At(g, Ui.Chk("Enable global hotkeys (mini window / theme / Smart clean, also when minimized)", Theme.Bg), 14, 122); chkHotkeys.Checked = c.GlobalHotkeys;
            lblHotkeyState = Lb(g, "", 36, 148, Theme.Small, Theme.Dim);
            Lb(g, "Leak: growth ≥", 14, 186, Theme.Base, Theme.Main);
            nudLeak = At(g, Ui.Num(1, 500, c.LeakMBPerMin, 66), 130, 182); Lb(g, "MB/min (for ≥3 min, steadily)", 202, 186, Theme.Small, Theme.Dim);
            chkRunaway = At(g, Ui.Chk("Runaway process ≥", Theme.Bg), 14, 224); chkRunaway.Checked = c.RunawayAlert;
            nudRunaway = At(g, Ui.Num(2, 600, c.RunawayMin, 60), 168, 221); Lb(g, "min: notify me (notify only, never acts)", 236, 226, Theme.Small, Theme.Dim);
            lblGenMon = Lb(g, "What to monitor and how often to refresh: see the 'Monitoring' tab above (with one-click presets: Real-time / Balanced / Light).", 14, 268, Theme.Small, Theme.Dim);
            InkButton bDir = btnGenDir = At(g, Ui.Btn("Open data folder", false, 130, 30), 14, 304);
            InkButton bLog = btnGenLog = At(g, Ui.Btn("Open log file", false, 130, 30), 154, 304);
            Label n = lblGenNote = Lb(g, "The sampling thread runs at low priority. When neither the window nor the mini window is visible, it drops to the tray sampling interval (3 s by default) and stops reading VRAM and power. Cleanup runs rate-limited on a background-mode thread. Settings are saved in the data folder as '" + Config.AppName + ".ini'. ", 14, 348, Theme.Small, Theme.Dim);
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
                    else SetStatus("No log file yet.");
                }
                catch { }
            };

            // ---- Appearance ----
            Section ap = new Section(); ap.Title = "APPEARANCE|Appearance and mini window"; secAppear = ap;
            Lb(ap, "Theme", 14, 40, Theme.Base, Theme.Main);
            segTheme = At(ap, new Segmented(new string[] { "Paper", "Ink" }, 22), 70, 34);
            segTheme.SelectedIndex = Theme.Dark ? 1 : 0;
            segTheme.SelectedChanged += delegate { if (!syncing) SetTheme(segTheme.SelectedIndex == 1); };
            Lb(ap, "Card style", 14, 86, Theme.Base, Theme.Main);
            segStyle = At(ap, new Segmented(new string[] { "Twin-circle drop", "Ruler drop" }, 14), 100, 80);
            segStyle.SelectedIndex = c.CardStyle;
            segStyle.SelectedChanged += delegate { if (!syncing) SetCardStyle(segStyle.SelectedIndex); };
            chkMini = At(ap, Ui.Chk("Mini window (small, always on top, draggable and resizable)", Theme.Bg), 14, 128); chkMini.Checked = c.MiniOn;
            chkMiniTop = At(ap, Ui.Chk("Keep the mini window on top", Theme.Bg), 14, 156); chkMiniTop.Checked = c.MiniTop;
            chkMiniFade = At(ap, Ui.Chk("Fade the mini window and click through in full-screen/games", Theme.Bg), 14, 184); chkMiniFade.Checked = c.MiniFade;
            Lb(ap, "Mini window opacity", 14, 226, Theme.Base, Theme.Main);
            segOpacity = At(ap, new Segmented(new string[] { "100%", "90%", "80%", "70%", "60%" }, 10), 14, 250);
            int oi = 0; for (int i = 0; i < OpacityLevels.Length; i++) if (c.MiniOpacity <= OpacityLevels[i]) oi = i;
            segOpacity.SelectedIndex = oi;
            lblKeys = Lb(ap, "In the window: Ctrl+B Paper/Ink   Ctrl+M mini window\n Ctrl+1~4 switch tab   Esc details → Overview   F5 refresh\nAnytime (global): —", 14, 300, Theme.Small, Theme.Dim);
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

            // ---- Mini window: form and shown items ----
            secFloat = BuildFloatSection();

            // ---- Log ----
            Section lg = new Section(); lg.Title = "LOG|Activity log (also written to logs\\" + Config.AppName + ".log)"; secLog = lg;
            lvLog = new DarkList();
            string[] hn = { "Time", "Level", "Message" };
            int[] hw = { 150, 64, 900 };
            for (int i = 0; i < 3; i++) { ColumnHeader h = new ColumnHeader(); h.Text = hn[i]; h.Width = S(hw[i]); lvLog.Columns.Add(h); }
            lvLog.EmptyText = "No log entries yet";
            lg.Controls.Add(lvLog);
            lg.Resize += delegate { lvLog.SetBounds(S(2), S(32), lg.Width - S(4), lg.Height - S(34)); };

            // ---- Updates & support (the update part, see MainForm.Update.cs) ----
            BuildUpdateSection();

            pSetGeneral.Controls.Add(g); pSetGeneral.Controls.Add(ap); pSetGeneral.Controls.Add(secFloat); pSetGeneral.Controls.Add(lg); pSetGeneral.Controls.Add(secUpdate);
            pSetGeneral.Resize += delegate { LayoutGeneralTab(); };
            pSetGeneral.VisibleChanged += delegate { if (pSetGeneral.Visible) LayoutGeneralTab(); };
            return page;
        }

        // General tab: row 1 "General / Appearance", row 2 "Mini window / Log", row 3 "Updates & support" (full width); if it is not tall enough, the whole page scrolls
        bool layingGeneral;
        Label lblGenMon, lblGenNote; InkButton btnGenDir, btnGenLog;      // English: stacked by their real heights in LayoutGeneralTab
        void LayoutGeneralTab()
        {
            if (layingGeneral || pSetGeneral.Width < 100) return;
            layingGeneral = true;
            try
            {
                int pad = S(16), gap = S(12), y0 = S(2), h1 = S(392), h3 = S(196);
                // English: the hint and the note in the General card wrap to more lines than the Chinese ones; stack them from their real heights
                // (at the width they get when the page scrolls) and make the first row of cards taller when needed
                {
                    int cw = (int)((pSetGeneral.Width - SystemInformation.VerticalScrollBarWidth - 2 * pad - gap) * 0.56) - S(28);
                    lblGenMon.AutoSize = false;
                    lblGenMon.SetBounds(S(14), S(268), cw, lblGenMon.GetPreferredSize(new Size(cw, 0)).Height);
                    btnGenDir.Top = btnGenLog.Top = lblGenMon.Bottom + S(8);
                    int ny = btnGenDir.Bottom + S(14);
                    lblGenNote.SetBounds(S(14), ny, cw, lblGenNote.GetPreferredSize(new Size(cw, 0)).Height);
                    h1 = Math.Max(h1, lblGenNote.Bottom + S(10));
                }
                // Work out the width up front from "will there be a vertical scroll bar": it used to use the ClientSize of the moment, and the vertical scroll bar only appeared after the first layout pass,
                // so the cards were 1 pixel wider than the visible width and an extra horizontal scroll bar appeared at the bottom
                int H = pSetGeneral.Height;
                bool vs = y0 + h1 + gap + S(344) + gap + h3 + S(12) > H;
                int W = pSetGeneral.Width - (vs ? SystemInformation.VerticalScrollBarWidth : 0);
                int colL = (int)((W - 2 * pad - gap) * 0.56), colR = W - 2 * pad - gap - colL;
                int h2 = Math.Max(S(344), H - y0 - h1 - gap - h3 - gap - S(12));      // The mini window card must fit the 9-row reorder list
                int total = y0 + h1 + gap + h2 + gap + h3 + S(12);
                pSetGeneral.AutoScrollMinSize = new Size(0, vs ? total : 0);
                int oy = pSetGeneral.AutoScrollPosition.Y;
                secGeneral.SetBounds(pad, y0 + oy, colL, h1);
                secAppear.SetBounds(pad + colL + gap, y0 + oy, colR, h1);
                secFloat.SetBounds(pad, y0 + h1 + gap + oy, colL, h2);
                secLog.SetBounds(pad + colL + gap, y0 + h1 + gap + oy, colR, h2);
                secUpdate.SetBounds(pad, y0 + h1 + gap + h2 + gap + oy, W - 2 * pad, h3);
                // Recompute the scroll range from the cards' new positions: if the window was narrowed while another page was shown, the scroll range still had the old width after switching over, giving an extra horizontal scroll bar
                pSetGeneral.PerformLayout();
            }
            finally { layingGeneral = false; }
        }

        // ============================ Settings · mini window form and shown items ============================
        InkCheck chkMiniVm, chkTierDrag, chkTierHover;
        ReorderList rlMini;
        Segmented segTier;
        static readonly string[] MiniItemNames = { "Commit charge", "Paging", "VRAM", "Power", "Temp / fans", "CPU usage / clock", "Biggest processes", "Disk & network", "System summary", "Trend sparkline" };
        // Rows of the mini window's Panel that can be reordered (id → index into MiniItemNames above)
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
            Section m = new Section(); m.Title = "FLOATING|Mini window form and shown items";
            Lb(m, "Form", 14, 42, Theme.Base, Theme.Main);
            segTier = At(m, new Segmented(MiniForm.TierNames, 12), 14, 66);
            segTier.SelectedChanged += delegate
            {
                if (syncing) return;
                int t = segTier.SelectedIndex;
                if (mini != null && !mini.IsDisposed) mini.SetTier(t, true);
                else { Config.Cur.MiniTier = t; Config.Cur.Save(); }
            };
            chkTierDrag = At(m, Ui.Chk("Change form when dragging the edges", Theme.Bg), 14, 108); chkTierHover = At(m, Ui.Chk("Expand small forms on hover", Theme.Bg), 14, 136);
            chkTierDrag.CheckedChanged += delegate { if (syncing) return; Config.Cur.MiniTierDrag = chkTierDrag.Checked; Config.Cur.Save(); };
            chkTierHover.CheckedChanged += delegate { if (syncing) return; Config.Cur.MiniTierHover = chkTierHover.Checked; Config.Cur.Save(); };
            Label note = Lb(m, "Drag the mini window's edges: dragging inward turns it into Mini panel → Island → Bubble, dragging outward turns it back. Double-click a small form to return to the Panel; hover over it for a moment to expand it temporarily.", 14, 174, Theme.Small, Theme.Dim);
            note.AutoSize = false; note.Size = new Size(S(300), S(100));      // English: up to five lines

            Label hd = Lb(m, "Panel rows, in order (last ones hide first)", 340, 42, Theme.Small, Theme.Dim);
            hd.AutoSize = false; hd.AutoEllipsis = true; hd.Size = new Size(S(320), S(18));
            chkMiniVm = At(m, Ui.Chk("Commit charge (at the top)", Theme.Bg), 340, 64);
            chkMiniVm.CheckedChanged += delegate { if (syncing) return; Config.Cur.MiniShowVm = chkMiniVm.Checked; Config.Cur.Save(); AfterMiniItemsChanged(); };
            rlMini = new ReorderList(); m.Controls.Add(rlMini);
            Label tip = Lb(m, "Drag ≡ to reorder, click to tick", 340, 0, Theme.Small, Theme.Dim);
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

        // Make the mini window controls match the config / current mini window state (does not write the config)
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
        // ============================ Settings page · Monitoring ============================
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
            "Real-time: everything on, fastest refresh, uses the most resources",
            "Balanced: the defaults, fine for everyday use",
            "Light: base sampling slowed to 2 s; VRAM ranking, GPU power, fan and disk/network reads off; temperature every 5 s; process table and tray sampling slower too" };

        static string[] SecLabels(int[] ms, int def)
        {
            string[] r = new string[ms.Length];
            for (int i = 0; i < ms.Length; i++) r[i] = (ms[i] / 1000) + " s" + (ms[i] == def ? " (default)" : "");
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
            Section m = Sec("MONITOR|What to monitor and how often"); m.Dock = DockStyle.Top; m.Height = S(594);
            host.Controls.Add(m);

            Lb(m, "Preset", 14, 46, Theme.Base, Theme.Main);
            segPreset = At(m, new Segmented(Config.PresetNames, 20), 92, 40);
            lblPresetNote = Lb(m, "", 380, 46, Theme.Small, Theme.Dim);

            Lb(m, "Monitored items (only ticked ones are read)", 14, 94, Theme.Small, Theme.Dim);
            Lb(m, "Interval", 372, 94, Theme.Small, Theme.Dim);
            Lb(m, "Cost per read / notes", 498, 94, Theme.Small, Theme.Dim);

            Lb(m, "Memory / commit / paging (base sampling, always on)", 36, 127, Theme.Base, Theme.Main);
            cmbInterval = At(m, Ui.Combo(SecLabels(BaseOpts, 1000), 110), 372, 122);
            Lb(m, "The beat for all items: nothing refreshes faster than this; slower saves more, but the auto policy and alerts react later too", 510, 127, Theme.Small, Theme.Dim);

            chkGpu = At(m, Ui.Chk("VRAM total and used", Theme.Bg), 14, 162);
            Lb(m, "Reads a few system counters along with the base sampling; almost no CPU", 510, 165, Theme.Small, Theme.Dim);

            chkVramTop = At(m, Ui.Chk("VRAM ranking (per app)", Theme.Bg), 14, 200);
            cmbVramMs = At(m, Ui.Combo(SecLabels(VramOpts, 3000), 110), 372, 198);
            Lb(m, "About 5 ms per read; feeds the Overview ranking, the mini window's small text and the 'VRAM' column on the Processes page", 510, 203, Theme.Small, Theme.Dim);

            chkPower = At(m, Ui.Chk("CPU power and battery", Theme.Bg), 14, 238);
            cmbPowerMs = At(m, Ui.Combo(SecLabels(PowerOpts, 1000), 110), 372, 236);
            Lb(m, "About 2–3 ms per read when idle; 10+ ms when the machine is busy, so Promus slows it down to keep it under about 1%. Read-only", 510, 241, Theme.Small, Theme.Dim);

            chkNvml = At(m, Ui.Chk("GPU power and temperature (NVML)", Theme.Bg), 14, 276);
            cmbNvmlMs = At(m, Ui.Combo(SecLabels(NvmlOpts, 2000), 110), 372, 274);
            Lb(m, "Under 0.1 ms per read, but loading the NVIDIA library costs about 20 MB of memory; dedicated GPU only", 510, 279, Theme.Small, Theme.Dim);

            chkThermal = At(m, Ui.Chk("CPU temperature · usage · clock", Theme.Bg), 14, 314);
            cmbThermalMs = At(m, Ui.Combo(SecLabels(ThermalOpts, 1000), 110), 372, 312);
            Lb(m, "About 1.6 ms per read (thermal zones 0.8 + per core 0.8); feeds CPU temperature, usage, clock and the per-core data on the 'Performance' page; no administrator rights needed", 510, 317, Theme.Small, Theme.Dim);

            chkFans = At(m, Ui.Chk("Fan speed (ASUS board interface)", Theme.Bg), 14, 352);
            cmbFanMs = At(m, Ui.Combo(SecLabels(FanOpts, 2000), 110), 372, 350);
            Lb(m, "Read-only; reads the ASUS ACPI interface (the same one Armoury Crate uses); needs administrator rights, cannot be read without them", 510, 355, Theme.Small, Theme.Dim);

            chkIo = At(m, Ui.Chk("Disk and network throughput", Theme.Bg), 14, 390);
            cmbIoMs = At(m, Ui.Combo(SecLabels(IoOpts, 2000), 110), 372, 388);
            Lb(m, "About 2 ms per read; only read when the Overview I/O block or the mini window shows disk/network; no administrator rights needed", 510, 393, Theme.Small, Theme.Dim);

            Lb(m, "Process table (source for leaks / handles / rules)", 36, 431, Theme.Base, Theme.Main);
            cmbProcMs = At(m, Ui.Combo(SecLabels(ProcOpts, 5000), 110), 372, 426);
            Lb(m, "About 9 ms per read; speeds up to 2 s while the 'Processes' page is open. The slower, the later leak/runaway detection and new rules kick in", 510, 431, Theme.Small, Theme.Dim);

            Lb(m, "Base sampling interval when hidden in the tray", 36, 469, Theme.Base, Theme.Main);
            cmbHiddenMs = At(m, Ui.Combo(SecLabels(HiddenOpts, 3000), 110), 372, 464);
            Lb(m, "With both windows closed only memory is sampled (no VRAM, power, temperature, fan or disk/network reads). Keep it at 10 s or less while the auto policy is on", 510, 469, Theme.Small, Theme.Dim);

            lblSelfCost = Lb(m, "", 14, 512, Theme.Base, Theme.Main);      // English: the note below takes two lines; moved up so the card still fits the minimum window
            Label note = Lb(m, "Unticked items are not read at all and cost nothing; changes apply immediately, no restart needed. While neither the window nor the mini window is visible, VRAM, power, temperature, fans and disk/network are never read. Hidden Overview blocks are not updated either.", 14, 554, Theme.Small, Theme.Dim);

            // Notes in the right-hand column (x = 510) and preset notes: wrap to two lines when the window is narrow, centered on their row, and no longer stick out of the card (two of them used to be cut off at the minimum window size).
            // The card height follows the note at the bottom (it used to be fixed at 594, 5 pixels taller than the minimum window allows, so the bottom border was cut off)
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
                    int w = Math.Max(S(120), m.Width - S(498) - S(14));      // English: the notes column starts 12 px further left (the notes are longer)
                    for (int i = 0; i < mDesc.Count; i++)
                    {
                        int h = mDesc[i].GetPreferredSize(new Size(w, 0)).Height;
                        mDesc[i].SetBounds(S(498), mMid[i] - h / 2, w, h);
                    }
                    int pw = Math.Max(S(120), m.Width - S(380) - S(14)), ph = lblPresetNote.GetPreferredSize(new Size(pw, 0)).Height;
                    lblPresetNote.SetBounds(S(380), presetMid - ph / 2, pw, ph);
                    int nw = m.Width - S(28), nh = note.GetPreferredSize(new Size(nw, 0)).Height;
                    note.SetBounds(S(14), S(540), nw, nh);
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
                SetStatus("Monitoring preset: " + PresetDesc[p]);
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
                if (!syncing) SetStatus(chkNvml.Checked ? "GPU power is now read via NVML; if the power row shows no GPU, this machine has no usable nvml.dll." : "NVML off: GPU power and temperature are no longer read.");
            };
            cmbNvmlMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.NvmlMs = NvmlOpts[cmbNvmlMs.SelectedIndex]; }); };
            chkThermal.CheckedChanged += delegate { chg(delegate { Config.Cur.ShowThermal = chkThermal.Checked; }); };
            cmbThermalMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.ThermalMs = ThermalOpts[cmbThermalMs.SelectedIndex]; }); };
            chkFans.CheckedChanged += delegate
            {
                chg(delegate { Config.Cur.ShowFans = chkFans.Checked; });
                if (!syncing && chkFans.Checked && !Sys.IsAdmin) SetStatus("Fan speed needs administrator rights: click 'Restricted mode · click to elevate' at the top right first.");
            };
            cmbFanMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.FanMs = FanOpts[cmbFanMs.SelectedIndex]; }); };
            chkIo.CheckedChanged += delegate { chg(delegate { Config.Cur.ShowIo = chkIo.Checked; }); };
            cmbIoMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.IoMs = IoOpts[cmbIoMs.SelectedIndex]; }); };
            cmbProcMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.ProcMs = ProcOpts[cmbProcMs.SelectedIndex]; }); };
            cmbHiddenMs.SelectedIndexChanged += delegate { chg(delegate { Config.Cur.HiddenMs = HiddenOpts[cmbHiddenMs.SelectedIndex]; }); };
            SyncMonitorControls();
            return host;
        }

        // Make the controls match the config (does not write it): ticks/intervals, which controls are enabled, which preset currently matches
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
                lblPresetNote.Text = p >= 0 ? PresetDesc[p] : "Custom: you changed options below individually, so no preset matches";
            }
            finally { syncing = was; }
        }

        void AfterMonitorChange()
        {
            SyncMonitorControls();
            Sampler.I.RefreshAll();      // New intervals apply immediately; slow items are each read once right away
            procStampSeen = -1;
        }

        // This program's own CPU / memory use (computed every ≥2.5 s, only while the "Monitoring" tab is visible), so users see the effect of a change right away
        Process selfProc; TimeSpan selfCpu0; DateTime selfAt0 = DateTime.MinValue;
        void UpdateSelfCost()
        {
            if (pSetMonitor == null || !pSetMonitor.Visible || lblSelfCost == null) return;
            if (selfProc == null) selfProc = Process.GetCurrentProcess();
            selfProc.Refresh();
            DateTime now = DateTime.UtcNow; TimeSpan cpu = selfProc.TotalProcessorTime;
            if (selfAt0 == DateTime.MinValue) { selfAt0 = now; selfCpu0 = cpu; lblSelfCost.Text = "Promus right now: measuring…"; return; }
            double dt = (now - selfAt0).TotalSeconds;
            if (dt < 2.5) return;
            double pct = 100.0 * (cpu - selfCpu0).TotalSeconds / dt;
            selfAt0 = now; selfCpu0 = cpu;
            lblSelfCost.Text = "Promus right now: CPU " + pct.ToString("0.0") + "% (of one core) · memory " + (selfProc.WorkingSet64 / 1048576) + " MB (working set). You are on the Settings page, so Overview drawing is not included.";
        }
        void UpdateLog()
        {
            List<LogEntry> ne = Log.Since(logSeq);
            if (ne.Count == 0) return;
            lvLog.BeginUpdate();
            foreach (LogEntry e in ne)
            {
                ListViewItem it = new ListViewItem(e.Time.ToString("MM-dd HH:mm:ss")); it.UseItemStyleForSubItems = false;
                Color lc = e.Level == "Error" ? Theme.Bad : (e.Level == "Warning" ? Theme.Warn : Theme.Main);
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
