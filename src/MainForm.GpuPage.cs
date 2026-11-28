using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace Promus
{
    // ============================ 显卡页:应用的显卡偏好一键切换 ============================
    // 对应 Windows「设置 → 系统 → 显示 → 图形」里每个应用的"节能 / 高性能 / 让 Windows 决定"。
    // 节能 = 这个程序下次启动时改用核显画图,不再占独显显存;高性能 = 指定独显;默认 = 恢复成让 Windows 决定。
    internal sealed partial class MainForm
    {
        sealed class GpuUndo { public string Label = ""; public List<PrefChange> Changes; }

        sealed class GpuSorter : IComparer
        {
            public int Col = 2; public bool Asc;
            public int Compare(object a, object b)
            {
                GpuRow x = ((ListViewItem)a).Tag as GpuRow, y = ((ListViewItem)b).Tag as GpuRow;
                if (x == null || y == null) return x == y ? 0 : (x == null ? -1 : 1);     // 刚加进列表、还没挂上数据的行
                int r;
                switch (Col)
                {
                    case 0: r = string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase); break;
                    case 1: r = x.Pref.CompareTo(y.Pref); break;
                    case 2: r = x.DBytes.CompareTo(y.DBytes); break;
                    case 3: r = x.IBytes.CompareTo(y.IBytes); break;
                    default: r = string.Compare(x.Status, y.Status, StringComparison.Ordinal); break;
                }
                if (r == 0) r = string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);
                if (r == 0) r = string.Compare(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);
                return Asc ? r : -r;
            }
        }

        DarkList lvGpu;
        DarkCombo cmbGpuFilter;
        TextBox txtGpuFind, txtKeep;
        Label lblGpuCount, lblGpuDetail, lblGpuPath, lblGpuHint, lblGpuBatch, lblKeepTip;
        InkButton btnGpuSaving, btnGpuHigh, btnGpuDefault, btnGpuAll, btnGpuAllBack, btnGpuUndo, btnGpuRefresh, btnKeepSave;
        readonly GpuScanner gpuScanner = new GpuScanner();
        readonly Dictionary<string, ListViewItem> gpuItems = new Dictionary<string, ListViewItem>(StringComparer.OrdinalIgnoreCase);
        readonly GpuSorter gpuSorter = new GpuSorter();
        readonly Stack<GpuUndo> gpuUndo = new Stack<GpuUndo>();
        List<GpuRow> gpuRows = new List<GpuRow>();
        DateTime gpuAt = DateTime.MinValue;
        static readonly string[] GpuFilters = { "占用独显的 + 已设置的", "只看占用独显的", "只看已设节能(核显)", "只看已设高性能(独显)", "全部" };

        Panel BuildGpuPage()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg;
            TableLayoutPanel tl = new TableLayoutPanel();
            tl.Dock = DockStyle.Fill; tl.ColumnCount = 2; tl.RowCount = 1; tl.BackColor = Theme.Bg;
            tl.Padding = new Padding(S(16), S(10), S(16), S(12));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(372)));
            page.Controls.Add(tl);

            // ---- 左:筛选 + 列表 ----
            Section left = Sec("GPU|应用的显卡偏好 · 节能 = 下次启动改用核显 · 名字前的小杯 = 占独显显存的比例"); left.Margin = new Padding(0, 0, S(12), 0);
            tl.Controls.Add(left, 0, 0);
            Lb(left, "显示", 14, 40, Theme.Small, Theme.Dim);
            cmbGpuFilter = At(left, Ui.Combo(GpuFilters, 196), 50, 36);
            Lb(left, "搜索", 262, 40, Theme.Small, Theme.Dim);
            txtGpuFind = At(left, Ui.Txt(150), 300, 36);
            btnGpuRefresh = At(left, Ui.Btn("刷新", false, 64, 28), 466, 35);
            lblGpuCount = Lb(left, "", 0, 40, Theme.Small, Theme.Dim);

            lvGpu = new DarkList();
            lvGpu.MultiSelect = true;
            string[] cols = { "应用", "偏好", "独显显存", "核显显存", "状态" };
            int[] widths = { 188, 104, 82, 82, 300 };
            for (int i = 0; i < cols.Length; i++)
            {
                ColumnHeader h = new ColumnHeader();
                h.Text = cols[i]; h.Width = S(widths[i]);
                if (i == 2 || i == 3) h.TextAlign = HorizontalAlignment.Right;
                lvGpu.Columns.Add(h);
            }
            lvGpu.SortCol = 2; lvGpu.SortAsc = false; gpuSorter.Col = 2; gpuSorter.Asc = false;
            lvGpu.ListViewItemSorter = gpuSorter;
            lvGpu.EmptyText = "没有符合条件的应用。\n换个「显示」条件,或点「刷新」。";
            lvGpu.ShareOf = delegate(ListViewItem it)
            {
                GpuRow r = it.Tag as GpuRow; MemSnap m = Sampler.I.Latest;
                if (r == null || m == null || m.VramUsed == 0) return 0;
                return Math.Min(1.0, Math.Sqrt((double)r.DBytes / m.VramUsed * 2.0));    // 开方刻度:小应用也看得见
            };
            left.Controls.Add(lvGpu);
            left.Resize += delegate { PlaceCount(left, lblGpuCount, btnGpuRefresh, lvGpu); };
            lvGpu.ColumnClick += delegate(object s, ColumnClickEventArgs e)
            {
                if (lvGpu.SortCol == e.Column) lvGpu.SortAsc = !lvGpu.SortAsc;
                else { lvGpu.SortCol = e.Column; lvGpu.SortAsc = e.Column == 0 || e.Column == 4; }
                gpuSorter.Col = lvGpu.SortCol; gpuSorter.Asc = lvGpu.SortAsc;
                lvGpu.Sort(); lvGpu.Invalidate();
            };
            lvGpu.SelectedIndexChanged += delegate { GpuSelChanged(); };
            lvGpu.MouseDoubleClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && lvGpu.GetItemAt(Math.Min(e.X, lvGpu.ClientSize.Width - 2), e.Y) != null) GpuToggleSelected();
            };
            lvGpu.MouseUp += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right) GpuContextMenu(e.Location); };
            cmbGpuFilter.SelectedIndexChanged += delegate { if (!syncing) RenderGpuList(); };
            txtGpuFind.TextChanged += delegate { RenderGpuList(); };
            btnGpuRefresh.Click += delegate { UpdateGpuPage(true); SetStatus("已刷新显卡页。"); };

            // ---- 右:切换 ----
            Section rc = Sec("SWITCH|切换 · 可多选 · 双击 = 节能 ⇄ 默认"); rc.Margin = new Padding(0);
            tl.Controls.Add(rc, 1, 0);
            lblGpuDetail = Lb(rc, "", 14, 40, Theme.Base, Theme.Main);
            lblGpuDetail.AutoSize = false; lblGpuDetail.Size = new Size(S(344), S(78));
            lblGpuPath = Lb(rc, "", 14, 120, Theme.Small, Theme.Dim);
            lblGpuPath.AutoSize = false; lblGpuPath.AutoEllipsis = true; lblGpuPath.Size = new Size(S(344), S(18));
            btnGpuSaving = At(rc, Ui.Btn("设为节能(核显)", true, 166, 32), 14, 148);
            btnGpuHigh = At(rc, Ui.Btn("设为高性能(独显)", false, 166, 32), 192, 148);
            btnGpuDefault = At(rc, Ui.Btn("恢复系统默认(让 Windows 决定)", false, 344, 30), 14, 188);
            lblGpuBatch = Lb(rc, "批量 —— 不用先选中", 14, 238, Theme.Small, Theme.Dim);
            btnGpuAll = At(rc, Ui.Btn("一键全部设为节能", true, 344, 34), 14, 260);
            btnGpuAllBack = At(rc, Ui.Btn("把所有已设节能的恢复系统默认", false, 344, 30), 14, 302);
            btnGpuUndo = At(rc, Ui.Btn("撤销上一次改动", false, 344, 30), 14, 340);
            lblKeepTip = Lb(rc, "保留独显名单 —— 「一键全部」会跳过(每行一个)", 14, 388, Theme.Small, Theme.Dim);
            txtKeep = At(rc, Ui.Txt(344), 14, 410);
            txtKeep.Multiline = true; txtKeep.ScrollBars = ScrollBars.Vertical; txtKeep.Height = S(96);
            txtKeep.Text = Config.Cur.KeepGpuText.Replace(",", "\r\n"); Ui.ScrollTheme(txtKeep);
            btnKeepSave = At(rc, Ui.Btn("保存名单", false, 110, 28), 14, 514);
            lblGpuHint = Lb(rc, "· 偏好只在程序下次启动时才读取;「状态」列会告诉你哪些已经落在核显上。\n· 系统进程(dwm、csrss)不是你的账户在运行,偏好可能根本不被读取,「一键全部」不动它们,要改请手动选。\n· 每次改动前都会把改动前的样子存成撤销文件(gpu-pref-backups\\),双击即可还原。\n· CUDA / 大模型不受这个偏好影响;名单里的程序和「游戏名单」里的程序一键全部时都会跳过。", 14, 560, Theme.Small, Theme.Dim);
            lblGpuHint.AutoSize = false;
            rc.Resize += delegate
            {
                int w = rc.Width - S(28);
                lblGpuDetail.Width = w; lblGpuPath.Width = w; txtKeep.Width = w;
                btnGpuDefault.Width = w; btnGpuAll.Width = w; btnGpuAllBack.Width = w; btnGpuUndo.Width = w;
                int half = (w - S(10)) / 2;
                btnGpuSaving.Width = half; btnGpuHigh.Width = half; btnGpuHigh.Left = S(14) + half + S(10);
                // 底部四条提示:高度按当前宽度折行后实际要的算(原来固定 104,第四条总被切掉)
                int need = lblGpuHint.GetPreferredSize(new Size(w, 0)).Height + S(2), keepTop = S(410), keepH = S(96);
                if (S(514) + btnKeepSave.Height + S(8) + need + S(10) <= rc.Height)
                {
                    // 够高:名单框 →「保存名单」→ 提示,从上往下排,提示贴底
                    txtKeep.SetBounds(S(14), keepTop, w, keepH);
                    btnKeepSave.Location = new Point(S(14), S(514));
                    lblGpuHint.SetBounds(S(14), Math.Max(btnKeepSave.Bottom + S(8), rc.Height - need - S(10)), w, need);
                }
                else
                {
                    // 不够高(最小窗口、默认窗口):「保存名单」挪到名单框右边,名单框最矮 3 行,省出来的高度给提示
                    int bw = btnKeepSave.Width;
                    keepH = Math.Max(S(56), Math.Min(keepH, rc.Height - S(10) - need - S(8) - keepTop));
                    txtKeep.SetBounds(S(14), keepTop, w - bw - S(8), keepH);
                    btnKeepSave.Location = new Point(S(14) + w - bw, keepTop);
                    lblGpuHint.SetBounds(S(14), keepTop + keepH + S(8), w, need);
                }
            };

            btnGpuSaving.Click += delegate { GpuSetSelected(GpuPref.Saving); };
            btnGpuHigh.Click += delegate { GpuSetSelected(GpuPref.High); };
            btnGpuDefault.Click += delegate { GpuSetSelected(GpuPref.Default); };
            btnGpuAll.Click += delegate { GpuBatchSaving(); };
            btnGpuAllBack.Click += delegate { GpuBatchBack(); };
            btnGpuUndo.Click += delegate { GpuDoUndo(); };
            btnKeepSave.Click += delegate
            {
                Config.Cur.KeepGpuText = string.Join(",", Config.SplitNames(txtKeep.Text).ToArray());
                Config.Cur.Save();
                txtKeep.Text = Config.Cur.KeepGpuText.Replace(",", "\r\n");
                UpdateGpuPage(true);
                SetStatus("保留独显名单已保存(进程名不区分大小写,省略 .exe 会自动补全)。");
            };

            tips.SetToolTip(btnGpuSaving, "把选中的应用设为「节能」:下次启动时改用核显,不再占独显显存");
            tips.SetToolTip(btnGpuHigh, "把选中的应用设为「高性能」:下次启动时指定用独显");
            tips.SetToolTip(btnGpuDefault, "删掉选中应用的偏好,恢复成「让 Windows 决定」");
            tips.SetToolTip(btnGpuAll, "把所有正在占用独显显存的应用一次设为节能(跳过系统进程、保留名单、游戏名单、已设高性能的)");
            tips.SetToolTip(btnGpuAllBack, "把当前所有已设为节能的应用一次恢复成系统默认");
            GpuSelChanged();
            return page;
        }

        // ---- 数据 ----
        void UpdateGpuPage(bool force)
        {
            if (!force && (DateTime.UtcNow - gpuAt).TotalSeconds < 3) return;
            gpuAt = DateTime.UtcNow;
            HashSet<string> keep = new HashSet<string>(Config.SplitNames(Config.Cur.KeepGpuText), StringComparer.OrdinalIgnoreCase);
            HashSet<string> games;
            lock (Config.Cur.Gate) { games = Config.Cur.GameSet; }
            gpuRows = gpuScanner.Scan(Sampler.I.Procs, GpuSplit.Read(), GpuPref.ReadAll(), keep, games);
            RenderGpuList();
        }

        static bool GpuShown(GpuRow r, int filter, string q)
        {
            if (q.Length > 0 && r.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && r.Path.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) return false;
            switch (filter)
            {
                case 0: return r.DBytes >= GpuScanner.UseBytes || r.Pref != GpuPref.Default || r.IBytes >= GpuScanner.ShowBytes;
                case 1: return r.DBytes >= GpuScanner.UseBytes;
                case 2: return r.Pref == GpuPref.Saving;
                case 3: return r.Pref == GpuPref.High;
                default: return true;
            }
        }

        void RenderGpuList()
        {
            if (lvGpu == null) return;
            int f = cmbGpuFilter.SelectedIndex, shown = 0;
            string q = txtGpuFind.Text.Trim();
            HashSet<string> want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            lvGpu.BeginUpdate();
            foreach (GpuRow r in gpuRows)
            {
                if (!GpuShown(r, f, q)) continue;
                shown++;
                string id = r.Id; want.Add(id);
                ListViewItem it;
                if (!gpuItems.TryGetValue(id, out it))
                {
                    it = new ListViewItem(r.Name); it.UseItemStyleForSubItems = false;
                    it.Tag = r;        // 先挂数据再加进列表:列表带排序器,加行时就会比较,Tag 为空会抛空引用
                    gpuItems[id] = it; lvGpu.Items.Add(it); changed = true;
                }
                it.Tag = r;
                FillGpuItem(it, r);
            }
            List<string> gone = new List<string>();
            foreach (string k in gpuItems.Keys) if (!want.Contains(k)) gone.Add(k);
            foreach (string k in gone) { lvGpu.Items.Remove(gpuItems[k]); gpuItems.Remove(k); changed = true; }
            if (changed) lvGpu.Sort();       // 只在增删行时重排:避免你正要点的那一行在刷新时跳走
            lvGpu.EndUpdate();
            lvGpu.Sync();
            lvGpu.Invalidate();

            int saved = 0, onDgpu = 0, cand = 0;
            foreach (GpuRow r in gpuRows)
            {
                if (r.Pref == GpuPref.Saving) saved++;
                if (r.DBytes >= GpuScanner.UseBytes) onDgpu++;
                if (GpuScanner.IsBatchCandidate(r)) cand++;
            }
            lblGpuCount.Text = shown + " 个应用 · 占独显 " + onDgpu + " · 已设节能 " + saved;
            PlaceCount(lblGpuCount.Parent, lblGpuCount, btnGpuRefresh, lvGpu);
            btnGpuAll.Text = cand > 0 ? "一键全部设为节能(" + cand + " 个)" : "一键全部设为节能(没有可切换的)";
            btnGpuAll.Enabled = cand > 0;
            btnGpuAllBack.Text = saved > 0 ? "把所有已设节能的恢复系统默认(" + saved + " 个)" : "把所有已设节能的恢复系统默认";
            btnGpuAllBack.Enabled = saved > 0;
            GpuSyncUndoButton();
            GpuSelChanged();
        }

        static string GpuMb(ulong b) { return b < (1UL << 20) ? "—" : Fmt.Mb(b); }

        void FillGpuItem(ListViewItem it, GpuRow r)
        {
            string nm = r.Name + (r.Count > 1 ? " ×" + r.Count : "");
            DarkList.SetCell(it, 0, nm, r.Running ? Theme.Main : Theme.Dim);
            Color pc = r.Pref == GpuPref.Saving ? Theme.Main : (r.Pref == GpuPref.High ? Theme.Warn : Theme.Dim);
            DarkList.SetCell(it, 1, r.CanSet || r.Raw != null ? GpuPref.PrefName(r.Pref) : "—", pc);
            DarkList.SetCell(it, 2, GpuMb(r.DBytes), r.DBytes >= GpuScanner.UseBytes ? Theme.Main : Theme.Dim);
            DarkList.SetCell(it, 3, GpuMb(r.IBytes), r.IBytes >= GpuScanner.ShowBytes ? Theme.Main : Theme.Dim);
            bool attn = r.Pref == GpuPref.Saving && r.Running && r.DBytes >= GpuScanner.UseBytes;
            DarkList.SetCell(it, 4, r.Status, attn ? Theme.Warn : (r.DBytes >= GpuScanner.UseBytes && r.Pref == GpuPref.Default ? Theme.Main : Theme.Dim));
        }

        List<GpuRow> GpuSelected()
        {
            List<GpuRow> l = new List<GpuRow>();
            if (lvGpu == null) return l;
            foreach (ListViewItem it in lvGpu.SelectedItems) { GpuRow r = it.Tag as GpuRow; if (r != null) l.Add(r); }
            return l;
        }

        void GpuSelChanged()
        {
            if (lblGpuDetail == null) return;
            List<GpuRow> sel = GpuSelected();
            int settable = 0;
            foreach (GpuRow r in sel) if (r.CanSet) settable++;
            if (sel.Count == 0)
            {
                lblGpuDetail.Text = "请在左侧选择一个或多个应用。\n\n不选也可以直接用下面的「批量」按钮。";
                lblGpuPath.Text = ""; tips.SetToolTip(lblGpuPath, "");
            }
            else if (sel.Count == 1)
            {
                GpuRow r = sel[0];
                lblGpuDetail.Text = r.Name + (r.Count > 0 ? "  ·  " + r.Count + " 个进程" : "  ·  没在运行")
                    + "\n当前:" + (r.CanSet || r.Raw != null ? GpuPref.PrefName(r.Pref) : "无法设置")
                    + "  ·  独显 " + GpuMb(r.DBytes) + " · 核显 " + GpuMb(r.IBytes)
                    + "\n" + r.Status;
                lblGpuPath.Text = r.Path.Length > 0 ? r.Path : (r.Key.Length > 0 ? r.Key : "");
                tips.SetToolTip(lblGpuPath, lblGpuPath.Text);
            }
            else
            {
                StringBuilder sb = new StringBuilder("已选 " + sel.Count + " 项,其中可设置 " + settable + " 项:\n");
                for (int i = 0; i < Math.Min(4, sel.Count); i++) sb.Append(i > 0 ? "、" : "").Append(sel[i].Name);
                if (sel.Count > 4) sb.Append(" 等");
                lblGpuDetail.Text = sb.ToString();
                lblGpuPath.Text = ""; tips.SetToolTip(lblGpuPath, "");
            }
            bool any = settable > 0;
            btnGpuSaving.Enabled = any; btnGpuHigh.Enabled = any; btnGpuDefault.Enabled = any;
        }

        // ---- 动作 ----
        void GpuPush(string label, List<PrefChange> done)
        {
            if (done.Count == 0) return;
            GpuUndo u = new GpuUndo(); u.Label = label; u.Changes = done;
            gpuUndo.Push(u);
            while (gpuUndo.Count > 20) { GpuUndo[] a = gpuUndo.ToArray(); gpuUndo.Clear(); for (int i = a.Length - 2; i >= 0; i--) gpuUndo.Push(a[i]); }
        }

        void GpuSyncUndoButton()
        {
            if (btnGpuUndo == null) return;
            btnGpuUndo.Enabled = gpuUndo.Count > 0;
            btnGpuUndo.Text = gpuUndo.Count > 0 ? "撤销:" + gpuUndo.Peek().Label + "(" + gpuUndo.Peek().Changes.Count + " 项)" : "撤销上一次改动";
        }

        // 把一批行设成同一个偏好;返回实际写入的项数(-1 = 出错)
        int GpuApply(List<GpuRow> rows, int pref, string label)
        {
            List<string> keys = new List<string>();
            int skipped = 0;
            foreach (GpuRow r in rows) { if (r.CanSet) keys.Add(r.Key); else skipped++; }
            string err;
            List<PrefChange> done = GpuPref.Apply(keys, pref, label, out err);
            if (err.Length > 0) { SetStatus("写入显卡偏好失败:" + err); return -1; }
            GpuPush(label, done);
            string msg = label + ":" + done.Count + " 项已写入";
            if (keys.Count - done.Count > 0) msg += "," + (keys.Count - done.Count) + " 项本来就是这个设置";
            if (skipped > 0) msg += "," + skipped + " 项没法设置(读不到路径或商店应用)";
            if (done.Count > 0 && pref != GpuPref.Default) msg += "。这些程序要重启后才生效";
            SetStatus(msg + "。");
            UpdateGpuPage(true);
            return done.Count;
        }

        void GpuSetSelected(int pref)
        {
            List<GpuRow> sel = GpuSelected();
            if (sel.Count == 0) { SetStatus("请先在列表里选中应用。"); return; }
            string what = pref == GpuPref.Saving ? "设为节能" : (pref == GpuPref.High ? "设为高性能" : "恢复默认");
            GpuApply(sel, pref, what + " ×" + sel.Count);
        }

        // 双击:节能 ⇄ 默认(已经是节能 → 恢复默认;其余 → 节能)
        void GpuToggleSelected()
        {
            List<GpuRow> sel = GpuSelected();
            if (sel.Count == 0) return;
            bool allSaving = true;
            foreach (GpuRow r in sel) if (r.CanSet && r.Pref != GpuPref.Saving) allSaving = false;
            GpuSetSelected(allSaving ? GpuPref.Default : GpuPref.Saving);
        }

        void GpuContextMenu(Point at)
        {
            ListViewItem hit = lvGpu.GetItemAt(Math.Min(at.X, lvGpu.ClientSize.Width - 2), at.Y);
            if (hit == null) return;
            if (!hit.Selected) { lvGpu.SelectedItems.Clear(); hit.Selected = true; }
            List<GpuRow> sel = GpuSelected();
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new DarkMenuRenderer();
            m.BackColor = Theme.Track; m.ForeColor = Theme.Main; m.Font = Theme.Base; m.ShowImageMargin = false;
            ToolStripMenuItem a = new ToolStripMenuItem("设为节能(核显)"); a.Click += delegate { GpuSetSelected(GpuPref.Saving); };
            ToolStripMenuItem b = new ToolStripMenuItem("设为高性能(独显)"); b.Click += delegate { GpuSetSelected(GpuPref.High); };
            ToolStripMenuItem c = new ToolStripMenuItem("恢复系统默认"); c.Click += delegate { GpuSetSelected(GpuPref.Default); };
            m.Items.Add(a); m.Items.Add(b); m.Items.Add(c);
            if (sel.Count == 1 && sel[0].Path.Length > 0)
            {
                string path = sel[0].Path;
                m.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem o = new ToolStripMenuItem("打开所在文件夹");
                o.Click += delegate { if (Demo.On) return; try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { } };      // 演示模式的路径是假的,不去开资源管理器
                ToolStripMenuItem cp = new ToolStripMenuItem("复制路径");
                cp.Click += delegate { try { Clipboard.SetText(path); SetStatus("已复制路径。"); } catch { } };
                m.Items.Add(o); m.Items.Add(cp);
            }
            m.Closed += delegate { BeginInvoke(new Action(m.Dispose)); };
            m.Show(lvGpu, at);
        }

        static string GpuNames(List<GpuRow> rows, int n)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Math.Min(n, rows.Count); i++) { if (i > 0) sb.Append("、"); sb.Append(rows[i].Name); if (rows[i].Count > 1) sb.Append("×" + rows[i].Count); }
            if (rows.Count > n) sb.Append(" 等 " + rows.Count + " 个");
            return sb.ToString();
        }

        void GpuBatchSaving()
        {
            List<GpuRow> cand = new List<GpuRow>();
            foreach (GpuRow r in gpuRows) if (GpuScanner.IsBatchCandidate(r)) cand.Add(r);
            if (cand.Count == 0) { SetStatus("没有可切换的:占独显的应用要么已设置过、要么在保留/游戏名单里、要么是系统进程。"); return; }
            if (MessageBox.Show(this, "将把 " + cand.Count + " 个正在占用独显显存的应用设为「节能」(下次启动改用核显):\n\n" + GpuNames(cand, 12)
                + "\n\n不会动:系统进程(dwm、csrss 等)、保留独显名单、游戏名单、已设为高性能的。\n改动前会自动存一份撤销文件,也可以在本页点「撤销」。\n\n继续吗?", "一键全部设为节能",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
            GpuApply(cand, GpuPref.Saving, "一键全部设为节能 ×" + cand.Count);
        }

        void GpuBatchBack()
        {
            List<GpuRow> saved = new List<GpuRow>();
            foreach (GpuRow r in gpuRows) if (r.Pref == GpuPref.Saving && r.CanSet) saved.Add(r);
            if (saved.Count == 0) { SetStatus("当前没有已设为节能的应用。"); return; }
            if (MessageBox.Show(this, "将把 " + saved.Count + " 个已设为「节能」的应用恢复成系统默认(让 Windows 决定):\n\n" + GpuNames(saved, 12)
                + "\n\n包括你之前在 Windows 设置里手动设置的。改动前会自动存撤销文件。继续吗?", "全部恢复系统默认",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            GpuApply(saved, GpuPref.Default, "全部节能恢复默认 ×" + saved.Count);
        }

        void GpuDoUndo()
        {
            if (gpuUndo.Count == 0) { SetStatus("没有可撤销的改动。"); return; }
            GpuUndo u = gpuUndo.Pop();
            string err;
            int n = GpuPref.Undo(u.Changes, out err);
            if (err.Length > 0) SetStatus("撤销失败:" + err);
            else SetStatus("已撤销「" + u.Label + "」:" + n + " 项还原成改动之前。");
            UpdateGpuPage(true);
        }
    }
}
