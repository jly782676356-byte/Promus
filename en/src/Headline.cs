using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Promus
{
    // The "one-line verdict" at the top of Overview: first the most urgent thing + a button that deals with it directly; if nothing is wrong, say "All good" and give a few key numbers
    internal sealed class HeadInfo
    {
        public int Level;              // 0 normal 2 attention (orange) 3 serious (red)
        public string Text = "", Sub = "";
        public string Action = "";     // Button text; empty = no button
        public string Kind = "";       // clean Smart clean / proc Processes page / proc-commit Processes page sorted by commit / proc-leak sorted by leak / gpu GPU page / perf hardware details
        public int More;               // How many more alerts there are besides this one
    }

    internal static class Headline
    {
        static string TopMem(MemSnap m, List<ProcRow> procs)
        {
            if (procs == null || procs.Count == 0) return "";
            List<TopItem> a, b;
            MainForm.TopLists(procs, m.Total, 2, out a, out b);
            List<string> parts = new List<string>();
            foreach (TopItem t in a)
            {
                string n = t.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t.Name.Substring(0, t.Name.Length - 4) : t.Name;
                parts.Add(n + (t.Count > 1 ? " ×" + t.Count : "") + " " + t.Value);
            }
            return string.Join(", ", parts.ToArray());
        }

        // Collect every alert that applies, by priority; the first becomes the headline, the rest are counted
        public static HeadInfo Build(MemSnap m, List<ProcRow> procs, List<GpuUse> gtop, CleanReport last, DateTime now)
        {
            List<HeadInfo> l = new List<HeadInfo>();
            if (m == null) { HeadInfo w = new HeadInfo(); w.Text = "Loading…"; return w; }
            string avail = Fmt.Bytes(m.Avail);
            string top = TopMem(m, procs);

            if (m.Level >= 3) l.Add(Make(3, "Memory critical: available " + avail, top.Length > 0 ? "Biggest: " + top : "", "Smart clean", "clean"));
            if (m.CommitLevel >= 3)
                l.Add(Make(3, "Commit charge " + m.CommitPct.ToString("0") + "%, close to the limit", "Opening more programs may fail with 'out of memory'; clearing caches won't bring it down, close the biggest committers: " + Advisor.TopBy(procs, true, 2), "View processes", "proc-commit"));
            if (m.Level == 2) l.Add(Make(2, "Memory tight: available " + avail, top.Length > 0 ? "Biggest: " + top : "", "Smart clean", "clean"));
            if (m.CommitLevel == 2)
            {
                string eta = m.CommitEtaMin >= 0 && m.CommitEtaMin < 180 ? "At this rate it fills up in " + Advisor.Mins(m.CommitEtaMin) + "; " : "";
                l.Add(Make(2, "Commit charge high: " + m.CommitPct.ToString("0") + "%", eta + "Biggest committers: " + Advisor.TopBy(procs, true, 2), "View processes", "proc-commit"));
            }
            if (procs != null)
            {
                ProcRow worst = null;
                foreach (ProcRow r in procs) if (r.Leak && !Protect.IsCritical(r.Name) && (worst == null || r.LeakSlope > worst.LeakSlope)) worst = r;
                if (worst != null)
                    l.Add(Make(2, "Suspected memory leak: " + worst.Name, "Private memory about +" + worst.LeakSlope.ToString("0.0") + " MB per minute, now " + Fmt.Bytes(worst.Commit), "View processes", "proc-leak"));
            }
            if (m.HardFaultAvg >= 300 && m.AvailPct < 30)
                l.Add(Make(2, "Heavy paging: " + m.HardFaultAvg.ToString("0") + " pages/s", "Available memory is low and the system is paging data in from disk; this is when things stutter", "Smart clean", "clean"));
            if (m.VramTotal > 0 && (double)m.VramUsed / m.VramTotal >= 0.9)
            {
                string vt = gtop == null ? "" : Gpu.TopText(gtop, 2, true);
                l.Add(Make(2, "VRAM nearly full: " + Fmt.Bytes(m.VramUsed) + " / " + Fmt.Bytes(m.VramTotal), vt.Length > 0 ? "Biggest: " + vt : "Games will have to put data in system memory and may drop frames", "View GPU", "gpu"));
            }
            int ct = m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0;
            int gt = m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0;
            if (ct >= 2 || gt >= 2)
            {
                bool cpu = ct >= gt;
                string what = cpu ? "CPU " + Math.Round(m.CpuTempC).ToString("0") + "°C" : "GPU " + m.GpuTempC + "°C";
                int lv = Math.Max(ct, gt);
                l.Add(Make(2, what + (lv >= 3 ? ", at throttling temperature" : ", running hot"), "Common on laptops under heavy load; if it stays like this it will throttle, so check the cooling and the performance mode", "View hardware", "perf"));
            }

            HeadInfo res;
            if (l.Count > 0)
            {
                res = l[0];
                res.More = l.Count - 1;
                if (res.More > 0) res.Sub = (res.Sub.Length > 0 ? res.Sub + " · " : "") + "+" + res.More + " more alerts";
                return res;
            }
            if (last != null && last.After != null && last.Before != null && (now - last.Time).TotalSeconds <= 20)
                return Make(0, "Just cleaned: available " + Fmt.Bytes(last.Before.Avail) + " → " + Fmt.Bytes(last.After.Avail), Fmt.Signed(last.AvailDelta) + " · took " + last.TotalMs + " ms · " + last.Source, "", "");
            List<string> p = new List<string>();
            p.Add("Memory " + Math.Round(m.UsedPct).ToString("0") + "% · available " + avail);
            if (m.CpuUtil >= 0) p.Add("CPU " + Math.Round(m.CpuUtil).ToString("0") + "%" + (m.CpuTempC >= 0 ? " " + Math.Round(m.CpuTempC).ToString("0") + "°C" : ""));
            else if (m.CpuTempC >= 0) p.Add("CPU " + Math.Round(m.CpuTempC).ToString("0") + "°C");
            if (m.VramTotal > 0) p.Add("VRAM " + Math.Round(100.0 * m.VramUsed / m.VramTotal).ToString("0") + "%" + (m.GpuTempC > 0 ? " · GPU " + m.GpuTempC + "°C" : ""));
            p.Add("Commit " + m.CommitPct.ToString("0") + "%");
            return Make(0, "All good", string.Join("  ·  ", p.ToArray()), "", "");
        }

        static HeadInfo Make(int lv, string text, string sub, string action, string kind)
        {
            HeadInfo h = new HeadInfo(); h.Level = lv; h.Text = text; h.Sub = sub ?? ""; h.Action = action; h.Kind = kind; return h;
        }
    }

    // Bar at the top of Overview: normally = one-line verdict + action button + "Edit layout"; while editing the layout = hints + "Add block" "Done";
    // while viewing details (Performance / GPU / Cleanup) = "← Overview" + title
    internal sealed class HeadBar : Panel
    {
        public enum Mode { Normal, Edit, Detail }
        Mode mode = Mode.Normal;
        HeadInfo info = new HeadInfo();
        string detailTitle = "", detailSub = "";
        public readonly InkButton BtnAction, BtnEdit, BtnAdd, BtnDone, BtnBack;
        public event Action<string> ActionClicked;

        public Mode CurMode { get { return mode; } }
        public HeadInfo Info { get { return info; } }

        public HeadBar()
        {
            SetStyle(Ui.Paint2, true);
            BackColor = Theme.Bg; Height = Ui.S(60);
            BtnAction = Ui.Btn("Smart clean", true, 104, 30);
            BtnEdit = Ui.Btn("Edit layout", false, 96, 30);
            BtnAdd = Ui.Btn("Add block ▾", false, 110, 30);
            BtnDone = Ui.Btn("Done", true, 80, 30);
            BtnBack = Ui.Btn("← Overview", false, 84, 30);
            Controls.Add(BtnAction); Controls.Add(BtnEdit); Controls.Add(BtnAdd); Controls.Add(BtnDone); Controls.Add(BtnBack);
            BtnAction.Click += delegate { if (ActionClicked != null) ActionClicked(info.Kind); };
            Resize += delegate { LayoutButtons(); };
            ApplyMode();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        public void SetMode(Mode m) { if (m == mode) return; mode = m; ApplyMode(); }
        public void SetDetail(string title, string sub) { detailTitle = title ?? ""; detailSub = sub ?? ""; Invalidate(); }

        public void SetInfo(HeadInfo h)
        {
            if (h == null) return;
            bool same = h.Level == info.Level && h.Text == info.Text && h.Sub == info.Sub && h.Action == info.Action && h.Kind == info.Kind;
            info = h;
            if (same) return;
            BtnAction.Text = h.Action;
            BtnAction.Primary = h.Kind == "clean";
            BtnAction.Font = BtnAction.Primary ? Theme.Bold : Theme.Base;
            ApplyMode();
        }

        void ApplyMode()
        {
            BtnAction.Visible = mode == Mode.Normal && info.Action.Length > 0;
            BtnEdit.Visible = mode == Mode.Normal;
            BtnAdd.Visible = BtnDone.Visible = mode == Mode.Edit;
            BtnBack.Visible = mode == Mode.Detail;
            LayoutButtons();
            Invalidate();
        }

        void LayoutButtons()
        {
            int y = (Height - BtnEdit.Height) / 2 - Ui.S(1);
            int x = Width - Ui.S(16);
            if (mode == Mode.Normal)
            {
                BtnEdit.Location = new Point(x - BtnEdit.Width, y); x = BtnEdit.Left - Ui.S(10);
                if (BtnAction.Visible)
                {
                    using (Graphics g = CreateGraphics()) BtnAction.Width = Math.Max(Ui.S(88), Ink.Measure(g, BtnAction.Text, BtnAction.Font).Width + Ui.S(28));
                    BtnAction.Location = new Point(x - BtnAction.Width, y);
                }
            }
            else if (mode == Mode.Edit)
            {
                BtnDone.Location = new Point(x - BtnDone.Width, y); x = BtnDone.Left - Ui.S(10);
                BtnAdd.Location = new Point(x - BtnAdd.Width, y);
            }
            BtnBack.Location = new Point(Ui.S(16), y);
        }

        int TextRight()
        {
            if (mode == Mode.Normal) return (BtnAction.Visible ? BtnAction.Left : BtnEdit.Left) - Ui.S(16);
            if (mode == Mode.Edit) return BtnAdd.Left - Ui.S(16);
            return Width - Ui.S(16);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            using (Pen p = new Pen(Theme.Border)) g.DrawLine(p, Ui.S(16), Height - 1, Width - Ui.S(16), Height - 1);
            int right = TextRight();
            string t, s; Color tc = Theme.Main; int x = Ui.S(16);
            if (mode == Mode.Detail)
            {
                x = BtnBack.Right + Ui.S(16);
                t = detailTitle; s = detailSub;
            }
            else if (mode == Mode.Edit)
            {
                t = "Edit layout"; s = "Drag to move · drag the bottom-right corner to resize (width spans columns) · × hides · long-press any card to drag it anytime · Esc ends";
            }
            else
            {
                t = info.Text; s = info.Sub; tc = info.Level >= 2 ? Theme.Level(info.Level) : Theme.Main;
                // Status dot: normal = small ink circle, attention = orange, serious = red
                int d = Ui.S(10), dy = Ui.S(17);
                using (SolidBrush b = new SolidBrush(info.Level >= 2 ? Theme.Level(info.Level) : Theme.Main)) g.FillEllipse(b, x, dy, d, d);
                x += d + Ui.S(10);
            }
            RectangleF tr = new RectangleF(x, Ui.S(6), Math.Max(10, right - x), Ui.S(28));
            Ink.Text(g, t, Theme.Head, tc, tr, StringAlignment.Near);
            if (s.Length > 0)
                TextRenderer.DrawText(g, s, Theme.Small, new Rectangle(x, Ui.S(34), Math.Max(10, right - x), Ui.S(18)), Theme.Dim,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }
}
