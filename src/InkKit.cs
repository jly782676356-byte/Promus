using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Promus
{
    internal sealed class InkCache : IDisposable
    {
        public Bitmap Bmp;
        public string Key = "";
        public void Dispose() { if (Bmp != null) { Bmp.Dispose(); Bmp = null; } }
    }

    // 墨滴 / 液面杯 / 标注框:从 Stilla的 InkPainter 移植而来
    internal static class Ink
    {
        static double Pct01(double p) { return Math.Max(0.0, Math.Min(100.0, p)) / 100.0; }

        // 墨滴图标:一大一小两个椭圆
        public static void Logo(Graphics g, float x, float y, float s, Color ink)
        {
            using (SolidBrush b = new SolidBrush(ink))
            {
                g.FillEllipse(b, x + 0.5f * s, y + 1f * s, 13f * s, 12f * s);
                g.FillEllipse(b, x + 12f * s, y + 2f * s, 9f * s, 8f * s);
            }
        }

        public static void Text(Graphics g, string t, Font f, Color c, RectangleF r, StringAlignment a)
        {
            if (string.IsNullOrEmpty(t)) return;
            TextFormatFlags fl = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            fl |= a == StringAlignment.Center ? TextFormatFlags.HorizontalCenter : (a == StringAlignment.Far ? TextFormatFlags.Right : TextFormatFlags.Left);
            TextRenderer.DrawText(g, t, f, Rectangle.Round(r), c, fl);
        }

        public static Size Measure(Graphics g, string t, Font f)
        {
            return TextRenderer.MeasureText(g, t, f, new Size(2000, 200), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        // 方形描边标注框:纸色底 + 墨色细框(悬浮窗里"5 小时""每周"那种)
        public static RectangleF Tag(Graphics g, string text, Font f, Color ink, Color paper, float x, float y, float s)
        {
            Size ts = Measure(g, text, f);
            RectangleF r = new RectangleF(x, y, ts.Width + 10f * s, ts.Height + 4f * s);
            using (SolidBrush b = new SolidBrush(paper)) g.FillRectangle(b, r);
            using (Pen p = new Pen(ink, 1f)) g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
            Text(g, text, f, ink, r, StringAlignment.Center);
            return r;
        }

        // 液面杯:圆里墨的高度 = fill(0~1)。选中时外面套一圈细线。liquid 通常等于 ink,需要提醒时换成橙/红。
        public static void Cup(Graphics g, RectangleF r, double fill, bool selected, float s, Color ink, Color paper, Color liquid)
        {
            if (selected)
            {
                RectangleF o = RectangleF.Inflate(r, 3f * s, 3f * s);
                using (Pen p = new Pen(ink, 1f)) g.DrawEllipse(p, o);
            }
            using (SolidBrush pb = new SolidBrush(paper)) g.FillEllipse(pb, r);
            float f = (float)Math.Max(0.0, Math.Min(1.0, fill));
            if (f > 0f)
            {
                GraphicsState st = g.Save();
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddEllipse(r);
                    g.SetClip(path, CombineMode.Intersect);
                }
                float top = r.Bottom - r.Height * f;
                using (SolidBrush ib = new SolidBrush(liquid)) g.FillRectangle(ib, r.X, top, r.Width, r.Bottom - top + 1f);
                g.Restore(st);
            }
            using (Pen p = new Pen(ink, 1f)) g.DrawEllipse(p, r);
        }

        // 墨滴双圆:两个圆环 = 两项指标(圆环颜色随等级变化);圆里墨滴的面积 = 比例,两滴靠近时粘在一起。
        public static void Diagram(Graphics g, RectangleF box, double pA, double pB, float s,
            Color ink, Color paper, Color soft, Color ringA, Color ringB, Font numFont, Font tagFont,
            string tA, string tB, string tagA, string tagB, InkCache cache)
        {
            int W = Math.Max(2, (int)Math.Ceiling(box.Width));
            int H = Math.Max(2, (int)Math.Ceiling(box.Height));
            float cy = box.Height / 2f;
            float R = Math.Min(box.Height * 0.40f, box.Width * 0.20f);
            float ax = box.Width * 0.33f, bx = box.Width * 0.67f;
            float ra = R * (float)Math.Sqrt(Pct01(pA));
            float rb = R * (float)Math.Sqrt(Pct01(pB));

            using (SolidBrush sb = new SolidBrush(soft)) g.FillRectangle(sb, box);

            // 坐标轴和刻度(线稿底纹)
            using (Pen axis = new Pen(Theme.A(70, ink), 1f))
            {
                g.DrawLine(axis, box.X, box.Y + cy, box.Right, box.Y + cy);
                g.DrawLine(axis, box.X + box.Width / 2f, box.Y, box.X + box.Width / 2f, box.Bottom);
                for (int k = 0; k <= 8; k++)
                {
                    float x = box.X + box.Width * k / 8f;
                    g.DrawLine(axis, x, box.Y + cy - 3f * s, x, box.Y + cy + 3f * s);
                }
            }

            // 外圈:满量的参考圆
            using (Pen pa = new Pen(ringA, 1.5f * s)) g.DrawEllipse(pa, box.X + ax - R, box.Y + cy - R, 2f * R, 2f * R);
            using (Pen pb = new Pen(ringB, 1.5f * s)) g.DrawEllipse(pb, box.X + bx - R, box.Y + cy - R, 2f * R, 2f * R);

            // 墨滴:数据没变就复用缓存的位图
            string key = string.Format(CultureInfo.InvariantCulture, "{0},{1},{2:F2},{3:F2},{4:F2},{5:F2},{6:F2},{7}", W, H, ra, rb, ax, bx, cy, ink.ToArgb());
            if (cache.Bmp == null || key != cache.Key)
            {
                if (cache.Bmp != null) cache.Bmp.Dispose();
                cache.Key = key;
                cache.Bmp = BuildInk(W, H, ax, cy, ra, bx, cy, rb, ink);
            }
            g.DrawImage(cache.Bmp, box.X, box.Y, W, H);

            // 数字写在墨滴中间:墨滴够大用纸色字,否则用墨色字
            Text(g, tA, numFont, ra >= 15f * s ? paper : ink, new RectangleF(box.X + ax - 70f * s, box.Y + cy - 26f * s, 140f * s, 52f * s), StringAlignment.Center);
            Text(g, tB, numFont, rb >= 15f * s ? paper : ink, new RectangleF(box.X + bx - 70f * s, box.Y + cy - 26f * s, 140f * s, 52f * s), StringAlignment.Center);

            // 标注框:A 在左上,B 在右下;引线指向对应的圆
            RectangleF tA_ = Tag(g, tagA, tagFont, ink, paper, box.X + 4f * s, box.Y + 4f * s, s);
            Size sz = Measure(g, tagB, tagFont);
            float bw = sz.Width + 10f * s;
            RectangleF tB_ = Tag(g, tagB, tagFont, ink, paper, box.Right - 4f * s - bw, box.Bottom - 4f * s - tA_.Height, s);
            using (Pen lp = new Pen(Theme.A(150, ink), 1f))
            {
                float d = R * 0.7071f;
                g.DrawLine(lp, tA_.Right, tA_.Bottom, box.X + ax - d, box.Y + cy - d);
                g.DrawLine(lp, tB_.Left, tB_.Top, box.X + bx + d, box.Y + cy + d);
            }
        }

        // 把"墨滴场"算成一张带透明度的位图:离圆心越近越黑,边界有 1 像素左右的抗锯齿过渡;两滴靠近时场叠加 → 粘连
        static Bitmap BuildInk(int W, int H, float ax, float ay, float ra, float bx, float by, float rb, Color ink)
        {
            int rgb = (ink.R << 16) | (ink.G << 8) | ink.B;
            int[] px = new int[W * H];
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    float sx = x + 0.5f, sy = y + 0.5f;
                    float f = 0f;
                    if (ra > 0f) { float dx = sx - ax, dy = sy - ay; f += ra * ra / (dx * dx + dy * dy + 0.01f); }
                    if (rb > 0f) { float dx = sx - bx, dy = sy - by; f += rb * rb / (dx * dx + dy * dy + 0.01f); }
                    float a = (f - 0.98f) / 0.04f;
                    if (a <= 0f) continue;
                    if (a > 1f) a = 1f;
                    px[y * W + x] = ((int)(a * 255f) << 24) | rgb;
                }
            }
            Bitmap bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(px, 0, bd.Scan0, px.Length);
            bmp.UnlockBits(bd);
            return bmp;
        }
    }
}
