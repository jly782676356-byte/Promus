using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Promus
{
    internal sealed class SnapProc
    {
        public string Name = ""; public int Pid; public long Create; public ulong WS, Priv, Commit, Vram; public int Handles;
    }

    internal sealed class SnapAll
    {
        public DateTime Time;
        public MemSnap Mem;
        public List<SnapProc> Procs = new List<SnapProc>();
        public string Label { get { return Time.ToString("HH:mm:ss") + " · " + Procs.Count + " 个进程 · 可用 " + Fmt.Bytes(Mem.Avail) + " · 提交 " + Fmt.Bytes(Mem.CommitTotal); } }
    }

    internal sealed class DiffRow
    {
        public string Name = ""; public int CountA, CountB;
        public ulong WsA, WsB, CommitA, CommitB, VramA, VramB; public long HandlesA, HandlesB;
        public long DWs { get { return (long)WsB - (long)WsA; } }
        public long DCommit { get { return (long)CommitB - (long)CommitA; } }
        public long DVram { get { return (long)VramB - (long)VramA; } }
        public long DHandles { get { return HandlesB - HandlesA; } }
        public long Score { get { return Math.Max(Math.Abs(DWs), Math.Max(Math.Abs(DCommit), Math.Abs(DVram))); } }
    }

    // 快照对比(类似 RAMMap 的前后对照):按进程名合并同名进程(chrome×N 算一个),只列变化明显的
    internal static class Snapshots
    {
        public static SnapAll Take()
        {
            SnapAll s = new SnapAll();
            s.Time = DateTime.Now;
            s.Mem = Sampler.I.Latest ?? Sampler.I.Capture();
            List<ProcRow> rows = Sampler.I.RefreshProcsNow();     // 现刷新一次,不用可能滞后几秒的缓存
            foreach (ProcRow r in rows ?? Sampler.I.Procs)
            {
                SnapProc p = new SnapProc();
                p.Name = r.Name; p.Pid = r.Pid; p.Create = r.CreateTime; p.WS = r.WS; p.Priv = r.PrivWS; p.Commit = r.Commit; p.Vram = r.VramBytes; p.Handles = r.Handles;
                s.Procs.Add(p);
            }
            return s;
        }

        static DiffRow Get(Dictionary<string, DiffRow> map, string name)
        {
            DiffRow d;
            if (!map.TryGetValue(name, out d)) { d = new DiffRow(); d.Name = name; map[name] = d; }
            return d;
        }

        public static List<DiffRow> Diff(SnapAll a, SnapAll b, ulong minChange)
        {
            Dictionary<string, DiffRow> map = new Dictionary<string, DiffRow>(StringComparer.OrdinalIgnoreCase);
            foreach (SnapProc p in a.Procs) { DiffRow d = Get(map, p.Name); d.CountA++; d.WsA += p.WS; d.CommitA += p.Commit; d.VramA += p.Vram; d.HandlesA += p.Handles; }
            foreach (SnapProc p in b.Procs) { DiffRow d = Get(map, p.Name); d.CountB++; d.WsB += p.WS; d.CommitB += p.Commit; d.VramB += p.Vram; d.HandlesB += p.Handles; }
            List<DiffRow> l = new List<DiffRow>();
            foreach (DiffRow d in map.Values)
                if (d.Score >= (long)minChange || Math.Abs(d.DHandles) >= 1000) l.Add(d);
            l.Sort(delegate(DiffRow x, DiffRow y) { return y.Score.CompareTo(x.Score); });
            return l;
        }
    }

    // 快照对比窗口:拍 A、做点什么、拍 B,看系统整体和每个进程的变化
    internal sealed class SnapshotForm : Form
    {
        SnapAll A, B;
        readonly InkButton btnA, btnB, btnClear;
        readonly Label lblA, lblB, lblHint;
        readonly Section sSum, sDiff;
        readonly DarkList lvSum, lvDiff;

        public SnapshotForm()
        {
            Text = "Promus · 快照对比";
            BackColor = Theme.Bg; ForeColor = Theme.Main; Font = Theme.Base;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.S(960), Ui.S(760)); MinimumSize = new Size(Ui.S(840), Ui.S(640));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            btnA = Ui.Btn("拍快照 A(之前)", true, 132, 32); btnA.Location = new Point(Ui.S(16), Ui.S(14));
            btnB = Ui.Btn("拍快照 B(之后)", true, 132, 32); btnB.Location = new Point(Ui.S(16), Ui.S(54));
            btnClear = Ui.Btn("清空", false, 72, 32); btnClear.Location = new Point(Ui.S(16) + Ui.S(132) + Ui.S(10), Ui.S(94));
            lblA = Ui.L("尚未拍摄", Theme.Small, Theme.Dim, Theme.Bg); lblA.Location = new Point(Ui.S(164), Ui.S(22));
            lblB = Ui.L("尚未拍摄", Theme.Small, Theme.Dim, Theme.Bg); lblB.Location = new Point(Ui.S(164), Ui.S(62));
            lblHint = Ui.L("用法:在做某件事之前拍 A,做完(比如启动游戏、跑完一个任务、关掉某个程序)再拍 B。同名进程会合并统计。", Theme.Small, Theme.Dim, Theme.Bg);
            lblHint.Location = new Point(Ui.S(16), Ui.S(102 + 38)); lblHint.AutoSize = true;
            btnClear.Location = new Point(Ui.S(164), Ui.S(94)); btnClear.Width = Ui.S(72);
            lblHint.Location = new Point(Ui.S(250), Ui.S(102));

            sSum = new Section(); sSum.Title = "SYSTEM|系统整体";
            lvSum = new DarkList();
            string[] c1 = { "项目", "A", "B", "变化" }; int[] w1 = { 170, 130, 130, 130 };
            for (int i = 0; i < 4; i++) { ColumnHeader h = new ColumnHeader(); h.Text = c1[i]; h.Width = Ui.S(w1[i]); if (i > 0) h.TextAlign = HorizontalAlignment.Right; lvSum.Columns.Add(h); }
            lvSum.EmptyText = "拍完 A 和 B 之后显示";
            sSum.Controls.Add(lvSum);

            sDiff = new Section(); sDiff.Title = "PROCESSES|按进程名汇总 · 只列变化 ≥ 32 MB 的(句柄 ≥ 1000)";
            lvDiff = new DarkList();
            string[] c2 = { "进程名", "数量", "工作集 A", "工作集 B", "Δ工作集", "Δ提交", "Δ显存", "Δ句柄" }; int[] w2 = { 200, 76, 90, 90, 96, 96, 90, 90 };
            for (int i = 0; i < c2.Length; i++) { ColumnHeader h = new ColumnHeader(); h.Text = c2[i]; h.Width = Ui.S(w2[i]); if (i > 0) h.TextAlign = HorizontalAlignment.Right; lvDiff.Columns.Add(h); }
            lvDiff.EmptyText = "拍完 A 和 B 之后显示";
            sDiff.Controls.Add(lvDiff);

            Controls.Add(btnA); Controls.Add(btnB); Controls.Add(btnClear); Controls.Add(lblA); Controls.Add(lblB); Controls.Add(lblHint);
            Controls.Add(sSum); Controls.Add(sDiff);
            Layout += delegate { LayoutAll(); };
            btnA.Click += delegate { A = Snapshots.Take(); Render(); };
            btnB.Click += delegate { B = Snapshots.Take(); Render(); };
            btnClear.Click += delegate { A = null; B = null; Render(); };
            LayoutAll();
        }

        public void TakeA() { A = Snapshots.Take(); Render(); }
        public void TakeB() { B = Snapshots.Take(); Render(); }
        List<DiffRow> lastDiff = new List<DiffRow>();
        public DiffRow DiffFor(string name) { return lastDiff.Find(delegate(DiffRow d) { return string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase); }); }
        public int DiffRowCount { get { return lvDiff.Items.Count; } }
        public string DiffFirstRow { get { return lvDiff.Items.Count > 0 ? lvDiff.Items[0].Text : ""; } }

        void LayoutAll()
        {
            int w = ClientSize.Width - Ui.S(32);
            sSum.SetBounds(Ui.S(16), Ui.S(138), w, Ui.S(292));
            lvSum.SetBounds(Ui.S(2), Ui.S(32), sSum.Width - Ui.S(4), sSum.Height - Ui.S(34));
            sDiff.SetBounds(Ui.S(16), Ui.S(138) + Ui.S(292) + Ui.S(12), w, Math.Max(Ui.S(120), ClientSize.Height - (Ui.S(138) + Ui.S(292) + Ui.S(12)) - Ui.S(16)));
            lvDiff.SetBounds(Ui.S(2), Ui.S(32), sDiff.Width - Ui.S(4), sDiff.Height - Ui.S(34));
            // 窗口变窄(最小 840)时,「进程名」列从 200 缩到最少 140,最后的「Δ句柄」不再被挤到横向滚动条后面。
            // 只在窗口宽度变了的时候调,用户自己拖过的列宽不会被别的布局事件改回去
            if (ClientSize.Width != diffLayoutW && lvDiff.IsHandleCreated && lvDiff.Columns.Count > 2)
            {
                diffLayoutW = ClientSize.Width;
                int mid = 0;
                for (int i = 1; i < lvDiff.Columns.Count - 1; i++) mid += lvDiff.Columns[i].Width;
                int c0 = Math.Max(Ui.S(140), Math.Min(Ui.S(200), lvDiff.ClientSize.Width - mid - Ui.S(90)));
                if (lvDiff.Columns[0].Width != c0) { lvDiff.Columns[0].Width = c0; lvDiff.Sync(); }
            }
        }
        int diffLayoutW = -1;

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitle(this); }
        public void OnThemeChanged() { if (IsHandleCreated) Ui.DarkTitle(this); Render(); Invalidate(true); }

        static Color DeltaColor(long d, bool upIsBad)
        {
            if (Math.Abs(d) < 8L * 1048576) return Theme.Dim;
            if (d > 0) return upIsBad && d >= 1073741824L ? Theme.Warn : Theme.Main;
            return Theme.Dim;
        }

        void SumRow(string name, string a, string b, long delta, string deltaText, Color c)
        {
            ListViewItem it = new ListViewItem(name); it.UseItemStyleForSubItems = false;
            DarkList.SetCell(it, 0, name, Theme.Main);
            DarkList.SetCell(it, 1, a, Theme.Dim);
            DarkList.SetCell(it, 2, b, Theme.Main);
            DarkList.SetCell(it, 3, deltaText, c);
            lvSum.Items.Add(it);
        }

        void Render()
        {
            lblA.Text = A == null ? "尚未拍摄" : "A  " + A.Label;
            lblB.Text = B == null ? "尚未拍摄" : "B  " + B.Label;
            lvSum.BeginUpdate(); lvSum.Items.Clear();
            lvDiff.BeginUpdate(); lvDiff.Items.Clear();
            if (A != null && B != null)
            {
                MemSnap a = A.Mem, b = B.Mem;
                SumRow("可用内存", Fmt.Bytes(a.Avail), Fmt.Bytes(b.Avail), (long)b.Avail - (long)a.Avail, Fmt.Signed((long)b.Avail - (long)a.Avail), Theme.Main);
                SumRow("进程使用", Fmt.Bytes(a.InUse), Fmt.Bytes(b.InUse), (long)b.InUse - (long)a.InUse, Fmt.Signed((long)b.InUse - (long)a.InUse), DeltaColor((long)b.InUse - (long)a.InUse, true));
                SumRow("备用(缓存)", Fmt.Bytes(a.Standby), Fmt.Bytes(b.Standby), (long)b.Standby - (long)a.Standby, Fmt.Signed((long)b.Standby - (long)a.Standby), Theme.Dim);
                SumRow("修改页", Fmt.Bytes(a.Modified), Fmt.Bytes(b.Modified), (long)b.Modified - (long)a.Modified, Fmt.Signed((long)b.Modified - (long)a.Modified), Theme.Dim);
                SumRow("已提交", Fmt.Bytes(a.CommitTotal), Fmt.Bytes(b.CommitTotal), (long)b.CommitTotal - (long)a.CommitTotal, Fmt.Signed((long)b.CommitTotal - (long)a.CommitTotal), DeltaColor((long)b.CommitTotal - (long)a.CommitTotal, true));
                if (a.VramTotal > 0 || b.VramTotal > 0)
                    SumRow("显存(已用)", Fmt.Bytes(a.VramUsed), Fmt.Bytes(b.VramUsed), (long)b.VramUsed - (long)a.VramUsed, Fmt.Signed((long)b.VramUsed - (long)a.VramUsed), DeltaColor((long)b.VramUsed - (long)a.VramUsed, true));
                SumRow("句柄总数", a.Handles.ToString("N0"), b.Handles.ToString("N0"), (long)b.Handles - (long)a.Handles, ((long)b.Handles - (long)a.Handles).ToString("+#,0;-#,0;0"), Theme.Dim);
                SumRow("进程数", a.Processes.ToString("N0"), b.Processes.ToString("N0"), (long)b.Processes - (long)a.Processes, ((long)b.Processes - (long)a.Processes).ToString("+#,0;-#,0;0"), Theme.Dim);

                List<DiffRow> rows = Snapshots.Diff(A, B, 32UL * 1048576UL);
                lastDiff = rows;
                int n = 0;
                foreach (DiffRow d in rows)
                {
                    if (++n > 300) break;
                    string name = d.Name + (d.CountA == 0 ? "  (新)" : (d.CountB == 0 ? "  (已退出)" : ""));
                    ListViewItem it = new ListViewItem(name); it.UseItemStyleForSubItems = false;
                    DarkList.SetCell(it, 0, name, d.CountB == 0 ? Theme.Dim : Theme.Main);
                    DarkList.SetCell(it, 1, d.CountA == d.CountB ? d.CountA.ToString() : d.CountA + "→" + d.CountB, Theme.Dim);
                    DarkList.SetCell(it, 2, Fmt.Bytes(d.WsA), Theme.Dim);
                    DarkList.SetCell(it, 3, Fmt.Bytes(d.WsB), Theme.Main);
                    DarkList.SetCell(it, 4, Math.Abs(d.DWs) < 1048576 ? "—" : Fmt.Signed(d.DWs), DeltaColor(d.DWs, true));
                    DarkList.SetCell(it, 5, Math.Abs(d.DCommit) < 1048576 ? "—" : Fmt.Signed(d.DCommit), DeltaColor(d.DCommit, true));
                    DarkList.SetCell(it, 6, Math.Abs(d.DVram) < 1048576 ? "—" : Fmt.Signed(d.DVram), DeltaColor(d.DVram, true));
                    DarkList.SetCell(it, 7, d.DHandles == 0 ? "—" : d.DHandles.ToString("+#,0;-#,0;0"), Math.Abs(d.DHandles) >= 10000 ? Theme.Warn : Theme.Dim);
                    lvDiff.Items.Add(it);
                }
            }
            lvSum.EndUpdate(); lvDiff.EndUpdate();
            lvSum.Sync(); lvDiff.Sync();
            lvDiff.EmptyText = A == null || B == null ? "拍完 A 和 B 之后显示" : "两次之间没有变化明显的进程";
        }
    }
}
