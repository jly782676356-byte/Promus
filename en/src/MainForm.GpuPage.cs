using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace Promus
{
    // ============================ GPU page: switch apps' GPU preference in one click ============================
    // Matches the per-app "Power saving / High performance / Let Windows decide" in Windows "Settings → System → Display → Graphics".
    // Power saving = the program renders on the iGPU from its next launch and no longer uses dGPU VRAM; High performance = assign the dGPU; Default = back to letting Windows decide.
    internal sealed partial class MainForm
    {
        sealed class GpuUndo { public string Label = ""; public List<PrefChange> Changes; }

        sealed class GpuSorter : IComparer
        {
            public int Col = 2; public bool Asc;
            public int Compare(object a, object b)
            {
                GpuRow x = ((ListViewItem)a).Tag as GpuRow, y = ((ListViewItem)b).Tag as GpuRow;
                if (x == null || y == null) return x == y ? 0 : (x == null ? -1 : 1);     // Rows just added to the list, with no data attached yet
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
        static readonly string[] GpuFilters = { "On dGPU + already set", "On dGPU only", "Power saving only", "High performance only", "All" };

        Panel BuildGpuPage()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg;
            TableLayoutPanel tl = new TableLayoutPanel();
            tl.Dock = DockStyle.Fill; tl.ColumnCount = 2; tl.RowCount = 1; tl.BackColor = Theme.Bg;
            tl.Padding = new Padding(S(16), S(10), S(16), S(12));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(372)));
            page.Controls.Add(tl);

            // ---- Left: filter + list ----
            Section left = Sec("GPU|Per-app GPU preference · Power saving = iGPU from next launch · cup = share of dGPU VRAM"); left.Margin = new Padding(0, 0, S(12), 0);
            tl.Controls.Add(left, 0, 0);
            Lb(left, "Show", 14, 40, Theme.Small, Theme.Dim);
            cmbGpuFilter = At(left, Ui.Combo(GpuFilters, 196), 50, 36);
            Lb(left, "Search", 262, 40, Theme.Small, Theme.Dim);
            txtGpuFind = At(left, Ui.Txt(146), 308, 36);      // English: "Search" is wider than the Chinese label
            btnGpuRefresh = At(left, Ui.Btn("Refresh", false, 64, 28), 466, 35);
            lblGpuCount = Lb(left, "", 0, 40, Theme.Small, Theme.Dim);

            lvGpu = new DarkList();
            lvGpu.MultiSelect = true;
            string[] cols = { "App", "Preference", "dGPU VRAM", "iGPU VRAM", "Status" };
            int[] widths = { 164, 120, 92, 80, 300 };      // English: room for "dGPU VRAM ▼" and "High performance"
            for (int i = 0; i < cols.Length; i++)
            {
                ColumnHeader h = new ColumnHeader();
                h.Text = cols[i]; h.Width = S(widths[i]);
                if (i == 2 || i == 3) h.TextAlign = HorizontalAlignment.Right;
                lvGpu.Columns.Add(h);
            }
            lvGpu.SortCol = 2; lvGpu.SortAsc = false; gpuSorter.Col = 2; gpuSorter.Asc = false;
            lvGpu.ListViewItemSorter = gpuSorter;
            lvGpu.EmptyText = "No matching apps.\nPick another 'Show' filter, or click 'Refresh'.";
            lvGpu.ShareOf = delegate(ListViewItem it)
            {
                GpuRow r = it.Tag as GpuRow; MemSnap m = Sampler.I.Latest;
                if (r == null || m == null || m.VramUsed == 0) return 0;
                return Math.Min(1.0, Math.Sqrt((double)r.DBytes / m.VramUsed * 2.0));    // Square-root scale: small apps are visible too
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
            btnGpuRefresh.Click += delegate { UpdateGpuPage(true); SetStatus("GPU page refreshed."); };

            // ---- Right: switch ----
            Section rc = Sec("SWITCH|Multi-select · double-click = Power saving ⇄ Default"); rc.Margin = new Padding(0);
            tl.Controls.Add(rc, 1, 0);
            lblGpuDetail = Lb(rc, "", 14, 40, Theme.Base, Theme.Main);
            lblGpuDetail.AutoSize = false; lblGpuDetail.Size = new Size(S(344), S(78));
            lblGpuPath = Lb(rc, "", 14, 120, Theme.Small, Theme.Dim);
            lblGpuPath.AutoSize = false; lblGpuPath.AutoEllipsis = true; lblGpuPath.Size = new Size(S(344), S(18));
            btnGpuSaving = At(rc, Ui.Btn("Power saving (iGPU)", true, 166, 32), 14, 148);
            btnGpuHigh = At(rc, Ui.Btn("High performance (dGPU)", false, 166, 32), 192, 148);
            btnGpuDefault = At(rc, Ui.Btn("Reset to system default (Let Windows decide)", false, 344, 30), 14, 188);
            lblGpuBatch = Lb(rc, "Batch — no selection needed", 14, 238, Theme.Small, Theme.Dim);
            btnGpuAll = At(rc, Ui.Btn("Set all to Power saving", true, 344, 34), 14, 260);
            btnGpuAllBack = At(rc, Ui.Btn("Reset all Power saving apps to default", false, 344, 30), 14, 302);
            btnGpuUndo = At(rc, Ui.Btn("Undo last change", false, 344, 30), 14, 340);
            lblKeepTip = Lb(rc, "Keep-on-dGPU list — skipped by 'Set all' (one per line)", 14, 388, Theme.Small, Theme.Dim);
            txtKeep = At(rc, Ui.Txt(344), 14, 410);
            txtKeep.Multiline = true; txtKeep.ScrollBars = ScrollBars.Vertical; txtKeep.Height = S(96);
            txtKeep.Text = Config.Cur.KeepGpuText.Replace(",", "\r\n"); Ui.ScrollTheme(txtKeep);
            btnKeepSave = At(rc, Ui.Btn("Save list", false, 110, 28), 14, 514);
            lblGpuHint = Lb(rc, "· Apps read the preference only at their next start; the 'Status' column shows which are already on the iGPU.\n· System processes (dwm, csrss) don't run as you and may ignore it; 'Set all' leaves them alone (select them by hand).\n· Each change first saves an undo file (gpu-pref-backups\\); double-click it to restore.\n· CUDA / local LLMs are not affected. 'Set all' skips apps on this list and on the game list.", 14, 560, Theme.Small, Theme.Dim);
            lblGpuHint.AutoSize = false;
            rc.Resize += delegate
            {
                int w = rc.Width - S(28);
                lblGpuDetail.Width = w; lblGpuPath.Width = w; txtKeep.Width = w;
                btnGpuDefault.Width = w; btnGpuAll.Width = w; btnGpuAllBack.Width = w; btnGpuUndo.Width = w;
                int half = (w - S(10)) / 2;
                btnGpuSaving.Width = half; btnGpuHigh.Width = half; btnGpuHigh.Left = S(14) + half + S(10);
                // The four hints at the bottom: height computed from what they really need after wrapping at the current width (it used to be fixed at 104, and the fourth hint was always cut off)
                int need = lblGpuHint.GetPreferredSize(new Size(w, 0)).Height + S(2), keepTop = S(410), keepH = S(96);
                if (S(514) + btnKeepSave.Height + S(8) + need + S(10) <= rc.Height)
                {
                    // Tall enough: list box → "Save list" → hints, stacked top to bottom, hints pinned to the bottom
                    txtKeep.SetBounds(S(14), keepTop, w, keepH);
                    btnKeepSave.Location = new Point(S(14), S(514));
                    lblGpuHint.SetBounds(S(14), Math.Max(btnKeepSave.Bottom + S(8), rc.Height - need - S(10)), w, need);
                }
                else
                {
                    // Not tall enough (minimum window, default window): "Save list" moves to the right of the list box, the list box is at least 3 lines tall, and the height saved goes to the hints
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
                SetStatus("Keep-on-dGPU list saved (process names are case-insensitive; .exe is added if omitted).");
            };

            tips.SetToolTip(btnGpuSaving, "Set the selected apps to 'Power saving': from their next launch they use the iGPU and no longer take dGPU VRAM");
            tips.SetToolTip(btnGpuHigh, "Set the selected apps to 'High performance': from their next launch they are assigned the dGPU");
            tips.SetToolTip(btnGpuDefault, "Remove the selected apps' preference, back to 'Let Windows decide'");
            tips.SetToolTip(btnGpuAll, "Set every app currently using dGPU VRAM to Power saving in one go (skips system processes, the keep-on-dGPU list, the game list and apps set to High performance)");
            tips.SetToolTip(btnGpuAllBack, "Reset every app currently set to Power saving to the system default in one go");
            GpuSelChanged();
            return page;
        }

        // ---- Data ----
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
                    it.Tag = r;        // Attach the data before adding to the list: the list has a sorter that compares as rows are added, and a null Tag throws a null reference
                    gpuItems[id] = it; lvGpu.Items.Add(it); changed = true;
                }
                it.Tag = r;
                FillGpuItem(it, r);
            }
            List<string> gone = new List<string>();
            foreach (string k in gpuItems.Keys) if (!want.Contains(k)) gone.Add(k);
            foreach (string k in gone) { lvGpu.Items.Remove(gpuItems[k]); gpuItems.Remove(k); changed = true; }
            if (changed) lvGpu.Sort();       // Re-sort only when rows are added or removed, so the row you are about to click doesn't jump away on refresh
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
            lblGpuCount.Text = shown + " apps · on dGPU " + onDgpu + " · Power saving " + saved;
            PlaceCount(lblGpuCount.Parent, lblGpuCount, btnGpuRefresh, lvGpu);
            btnGpuAll.Text = cand > 0 ? "Set all to Power saving (" + cand + ")" : "Set all to Power saving (nothing to switch)";
            btnGpuAll.Enabled = cand > 0;
            btnGpuAllBack.Text = saved > 0 ? "Reset all Power saving apps to default (" + saved + ")" : "Reset all Power saving apps to default";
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
            // English: the list column shows "Power saving" / "High performance" without "(iGPU)" / "(dGPU)", which don't fit (the buttons and details keep them)
            DarkList.SetCell(it, 1, r.CanSet || r.Raw != null ? GpuPref.PrefName(r.Pref).Replace(" (iGPU)", "").Replace(" (dGPU)", "") : "—", pc);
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
                lblGpuDetail.Text = "Select one or more apps on the left.\n\nOr use the 'Batch' buttons below without selecting anything.";
                lblGpuPath.Text = ""; tips.SetToolTip(lblGpuPath, "");
            }
            else if (sel.Count == 1)
            {
                GpuRow r = sel[0];
                lblGpuDetail.Text = r.Name + (r.Count > 0 ? "  ·  " + r.Count + " processes" : "  ·  not running")
                    + "\nCurrent: " + (r.CanSet || r.Raw != null ? GpuPref.PrefName(r.Pref) : "can't be set")
                    + "  ·  dGPU " + GpuMb(r.DBytes) + " · iGPU " + GpuMb(r.IBytes)
                    + "\n" + r.Status;
                lblGpuPath.Text = r.Path.Length > 0 ? r.Path : (r.Key.Length > 0 ? r.Key : "");
                tips.SetToolTip(lblGpuPath, lblGpuPath.Text);
            }
            else
            {
                StringBuilder sb = new StringBuilder("Selected " + sel.Count + " items, of which " + settable + " can be set:\n");
                for (int i = 0; i < Math.Min(4, sel.Count); i++) sb.Append(i > 0 ? ", " : "").Append(sel[i].Name);
                if (sel.Count > 4) sb.Append(" …");
                lblGpuDetail.Text = sb.ToString();
                lblGpuPath.Text = ""; tips.SetToolTip(lblGpuPath, "");
            }
            bool any = settable > 0;
            btnGpuSaving.Enabled = any; btnGpuHigh.Enabled = any; btnGpuDefault.Enabled = any;
        }

        // ---- Actions ----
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
            btnGpuUndo.Text = gpuUndo.Count > 0 ? "Undo: " + gpuUndo.Peek().Label + " (" + gpuUndo.Peek().Changes.Count + " items)" : "Undo last change";
        }

        // Set a batch of rows to the same preference; returns the number of entries actually written (-1 = error)
        int GpuApply(List<GpuRow> rows, int pref, string label)
        {
            List<string> keys = new List<string>();
            int skipped = 0;
            foreach (GpuRow r in rows) { if (r.CanSet) keys.Add(r.Key); else skipped++; }
            string err;
            List<PrefChange> done = GpuPref.Apply(keys, pref, label, out err);
            if (err.Length > 0) { SetStatus("Failed to write GPU preferences: " + err); return -1; }
            GpuPush(label, done);
            string msg = label + ": " + done.Count + " written";
            if (keys.Count - done.Count > 0) msg += ", " + (keys.Count - done.Count) + " already had this setting";
            if (skipped > 0) msg += ", " + skipped + " can't be set (path unreadable or Store app)";
            if (done.Count > 0 && pref != GpuPref.Default) msg += ". Restart these programs for it to take effect";
            SetStatus(msg + ". ");
            UpdateGpuPage(true);
            return done.Count;
        }

        void GpuSetSelected(int pref)
        {
            List<GpuRow> sel = GpuSelected();
            if (sel.Count == 0) { SetStatus("Select apps in the list first."); return; }
            string what = pref == GpuPref.Saving ? "Set to Power saving" : (pref == GpuPref.High ? "Set to High performance" : "Restore defaults");
            GpuApply(sel, pref, what + " ×" + sel.Count);
        }

        // Double-click: Power saving ⇄ Default (already Power saving → back to default; otherwise → Power saving)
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
            ToolStripMenuItem a = new ToolStripMenuItem("Power saving (iGPU)"); a.Click += delegate { GpuSetSelected(GpuPref.Saving); };
            ToolStripMenuItem b = new ToolStripMenuItem("High performance (dGPU)"); b.Click += delegate { GpuSetSelected(GpuPref.High); };
            ToolStripMenuItem c = new ToolStripMenuItem("Reset to system default"); c.Click += delegate { GpuSetSelected(GpuPref.Default); };
            m.Items.Add(a); m.Items.Add(b); m.Items.Add(c);
            if (sel.Count == 1 && sel[0].Path.Length > 0)
            {
                string path = sel[0].Path;
                m.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem o = new ToolStripMenuItem("Open file location");
                o.Click += delegate { if (Demo.On) return; try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { } };      // In demo mode the paths are fake; don't open Explorer
                ToolStripMenuItem cp = new ToolStripMenuItem("Copy path");
                cp.Click += delegate { try { Clipboard.SetText(path); SetStatus("Path copied."); } catch { } };
                m.Items.Add(o); m.Items.Add(cp);
            }
            m.Closed += delegate { BeginInvoke(new Action(m.Dispose)); };
            m.Show(lvGpu, at);
        }

        static string GpuNames(List<GpuRow> rows, int n)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Math.Min(n, rows.Count); i++) { if (i > 0) sb.Append(", "); sb.Append(rows[i].Name); if (rows[i].Count > 1) sb.Append("×" + rows[i].Count); }
            if (rows.Count > n) sb.Append(" … total " + rows.Count + "");
            return sb.ToString();
        }

        void GpuBatchSaving()
        {
            List<GpuRow> cand = new List<GpuRow>();
            foreach (GpuRow r in gpuRows) if (GpuScanner.IsBatchCandidate(r)) cand.Add(r);
            if (cand.Count == 0) { SetStatus("Nothing to switch: every app on the dGPU is either already set, on the keep-on-dGPU/game list, or a system process."); return; }
            if (MessageBox.Show(this, "" + cand.Count + " apps currently using dGPU VRAM will be set to 'Power saving' (they use the iGPU from their next launch):\n\n" + GpuNames(cand, 12)
                + "\n\nLeft alone: system processes (dwm, csrss, etc.), the keep-on-dGPU list, the game list, and apps set to High performance.\nAn undo file is saved automatically before the change; you can also click 'Undo' on this page.\n\nContinue?", "Set all to Power saving",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
            GpuApply(cand, GpuPref.Saving, "Set all to Power saving ×" + cand.Count);
        }

        void GpuBatchBack()
        {
            List<GpuRow> saved = new List<GpuRow>();
            foreach (GpuRow r in gpuRows) if (r.Pref == GpuPref.Saving && r.CanSet) saved.Add(r);
            if (saved.Count == 0) { SetStatus("No apps are currently set to Power saving."); return; }
            if (MessageBox.Show(this, "" + saved.Count + " apps set to 'Power saving' will be reset to the system default (Let Windows decide):\n\n" + GpuNames(saved, 12)
                + "\n\nThis includes any you set by hand in Windows Settings. An undo file is saved automatically before the change. Continue?", "Reset all to system default",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            GpuApply(saved, GpuPref.Default, "Reset all Power saving ×" + saved.Count);
        }

        void GpuDoUndo()
        {
            if (gpuUndo.Count == 0) { SetStatus("Nothing to undo."); return; }
            GpuUndo u = gpuUndo.Pop();
            string err;
            int n = GpuPref.Undo(u.Changes, out err);
            if (err.Length > 0) SetStatus("Undo failed: " + err);
            else SetStatus("Undid '" + u.Label + "':" + n + " items restored to their earlier state.");
            UpdateGpuPage(true);
        }
    }
}
