using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Promus
{
    // 总览顶部的"一句话结论":先说最要紧的一件事 + 一个直接处理的按钮;没事就说"一切正常"并给出几个关键数字
    internal sealed class HeadInfo
    {
        public int Level;              // 0 正常 2 注意(橙) 3 严重(红)
        public string Text = "", Sub = "";
        public string Action = "";     // 按钮上的字;空 = 不显示按钮
        public string Kind = "";       // clean 智能清理 / proc 进程页 / proc-commit 进程页按提交排 / proc-leak 按泄漏排 / gpu 显卡页 / perf 硬件详情
        public int More;               // 除了这一条还有几项提醒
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
            return string.Join("、", parts.ToArray());
        }

        // 按优先级收集所有成立的提醒,第一条做标题,其余计数
        public static HeadInfo Build(MemSnap m, List<ProcRow> procs, List<GpuUse> gtop, CleanReport last, DateTime now)
        {
            List<HeadInfo> l = new List<HeadInfo>();
            if (m == null) { HeadInfo w = new HeadInfo(); w.Text = "正在读取…"; return w; }
            string avail = Fmt.Bytes(m.Avail);
            string top = TopMem(m, procs);

            if (m.Level >= 3) l.Add(Make(3, "内存危急:可用只剩 " + avail, top.Length > 0 ? "占得最多:" + top : "", "智能清理", "clean"));
            if (m.CommitLevel >= 3)
                l.Add(Make(3, "提交量 " + m.CommitPct.ToString("0") + "%,快到上限了", "再开程序可能报「内存不足」;清缓存降不下来,要关掉提交大户:" + Advisor.TopBy(procs, true, 2), "看进程", "proc-commit"));
            if (m.Level == 2) l.Add(Make(2, "内存偏紧:可用 " + avail, top.Length > 0 ? "占得最多:" + top : "", "智能清理", "clean"));
            if (m.CommitLevel == 2)
            {
                string eta = m.CommitEtaMin >= 0 && m.CommitEtaMin < 180 ? "按现在的增速约 " + Advisor.Mins(m.CommitEtaMin) + "后到顶;" : "";
                l.Add(Make(2, "提交量偏高:" + m.CommitPct.ToString("0") + "%", eta + "提交大户:" + Advisor.TopBy(procs, true, 2), "看进程", "proc-commit"));
            }
            if (procs != null)
            {
                ProcRow worst = null;
                foreach (ProcRow r in procs) if (r.Leak && !Protect.IsCritical(r.Name) && (worst == null || r.LeakSlope > worst.LeakSlope)) worst = r;
                if (worst != null)
                    l.Add(Make(2, "疑似内存泄漏:" + worst.Name, "私有内存每分钟约 +" + worst.LeakSlope.ToString("0.0") + " MB,现在 " + Fmt.Bytes(worst.Commit), "看进程", "proc-leak"));
            }
            if (m.HardFaultAvg >= 300 && m.AvailPct < 30)
                l.Add(Make(2, "正在频繁换页:" + m.HardFaultAvg.ToString("0") + " 页/秒", "可用内存不多,系统在从磁盘换入数据,这时候会卡", "智能清理", "clean"));
            if (m.VramTotal > 0 && (double)m.VramUsed / m.VramTotal >= 0.9)
            {
                string vt = gtop == null ? "" : Gpu.TopText(gtop, 2, true);
                l.Add(Make(2, "显存快满:" + Fmt.Bytes(m.VramUsed) + " / " + Fmt.Bytes(m.VramTotal), vt.Length > 0 ? "占得最多:" + vt : "游戏会被迫把数据放进系统内存,可能掉帧", "看显卡", "gpu"));
            }
            int ct = m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0;
            int gt = m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0;
            if (ct >= 2 || gt >= 2)
            {
                bool cpu = ct >= gt;
                string what = cpu ? "CPU " + Math.Round(m.CpuTempC).ToString("0") + "°C" : "GPU " + m.GpuTempC + "°C";
                int lv = Math.Max(ct, gt);
                l.Add(Make(2, what + (lv >= 3 ? ",到降频温度了" : ",偏热"), "高负载时笔记本常见;一直这样会降频,可以检查散热和性能模式", "看硬件", "perf"));
            }

            HeadInfo res;
            if (l.Count > 0)
            {
                res = l[0];
                res.More = l.Count - 1;
                if (res.More > 0) res.Sub = (res.Sub.Length > 0 ? res.Sub + " · " : "") + "另有 " + res.More + " 项提醒";
                return res;
            }
            if (last != null && last.After != null && last.Before != null && (now - last.Time).TotalSeconds <= 20)
                return Make(0, "刚清理完:可用 " + Fmt.Bytes(last.Before.Avail) + " → " + Fmt.Bytes(last.After.Avail), Fmt.Signed(last.AvailDelta) + " · 耗时 " + last.TotalMs + " ms · " + last.Source, "", "");
            List<string> p = new List<string>();
            p.Add("内存 " + Math.Round(m.UsedPct).ToString("0") + "% · 可用 " + avail);
            if (m.CpuUtil >= 0) p.Add("CPU " + Math.Round(m.CpuUtil).ToString("0") + "%" + (m.CpuTempC >= 0 ? " " + Math.Round(m.CpuTempC).ToString("0") + "°C" : ""));
            else if (m.CpuTempC >= 0) p.Add("CPU " + Math.Round(m.CpuTempC).ToString("0") + "°C");
            if (m.VramTotal > 0) p.Add("显存 " + Math.Round(100.0 * m.VramUsed / m.VramTotal).ToString("0") + "%" + (m.GpuTempC > 0 ? " · GPU " + m.GpuTempC + "°C" : ""));
            p.Add("提交 " + m.CommitPct.ToString("0") + "%");
            return Make(0, "一切正常", string.Join("  ·  ", p.ToArray()), "", "");
        }

        static HeadInfo Make(int lv, string text, string sub, string action, string kind)
        {
            HeadInfo h = new HeadInfo(); h.Level = lv; h.Text = text; h.Sub = sub ?? ""; h.Action = action; h.Kind = kind; return h;
        }
    }

    // 总览顶部的一条:平时 = 一句话结论 + 处理按钮 + 「编辑布局」;编辑布局时 = 操作提示 + 「添加板块」「完成」;
    // 看详情(性能 / 显卡 / 清理)时 = 「← 总览」+ 标题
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
            BtnAction = Ui.Btn("智能清理", true, 104, 30);
            BtnEdit = Ui.Btn("编辑布局", false, 96, 30);
            BtnAdd = Ui.Btn("添加板块 ▾", false, 110, 30);
            BtnDone = Ui.Btn("完成", true, 80, 30);
            BtnBack = Ui.Btn("← 总览", false, 84, 30);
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
                t = "编辑布局"; s = "拖动卡片换位置 · 拖右下角改大小(宽可以占几列) · 点 × 隐藏 · 平时长按任意卡片也能直接拖 · Esc 结束";
            }
            else
            {
                t = info.Text; s = info.Sub; tc = info.Level >= 2 ? Theme.Level(info.Level) : Theme.Main;
                // 状态点:正常 = 墨色小圆,注意 = 橙,严重 = 红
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
