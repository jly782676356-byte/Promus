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

    // Ink drop / liquid cup / callout box: ported from Stilla's InkPainter
    internal static class Ink
    {
        static double Pct01(double p) { return Math.Max(0.0, Math.Min(100.0, p)) / 100.0; }

        // Ink drop icon: one big and one small ellipse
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

        // Square outlined callout box: paper background + thin ink frame (the "5 hours" / "weekly" kind in the mini window)
        public static RectangleF Tag(Graphics g, string text, Font f, Color ink, Color paper, float x, float y, float s)
        {
            Size ts = Measure(g, text, f);
            RectangleF r = new RectangleF(x, y, ts.Width + 10f * s, ts.Height + 4f * s);
            using (SolidBrush b = new SolidBrush(paper)) g.FillRectangle(b, r);
            using (Pen p = new Pen(ink, 1f)) g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
            Text(g, text, f, ink, r, StringAlignment.Center);
            return r;
        }

        // Liquid cup: height of the ink in the circle = fill (0~1). When selected, a thin ring goes around it. liquid is usually ink; switch to orange/red when an alert is needed.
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

        // Ink-drop double ring: two rings = two metrics (ring color follows the level); area of the drop inside a ring = the ratio; two drops close together stick to each other.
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

            // Axes and ticks (line-art background)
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

            // Outer ring: reference circle for the full amount
            using (Pen pa = new Pen(ringA, 1.5f * s)) g.DrawEllipse(pa, box.X + ax - R, box.Y + cy - R, 2f * R, 2f * R);
            using (Pen pb = new Pen(ringB, 1.5f * s)) g.DrawEllipse(pb, box.X + bx - R, box.Y + cy - R, 2f * R, 2f * R);

            // Ink drops: reuse the cached bitmap while the data hasn't changed
            string key = string.Format(CultureInfo.InvariantCulture, "{0},{1},{2:F2},{3:F2},{4:F2},{5:F2},{6:F2},{7}", W, H, ra, rb, ax, bx, cy, ink.ToArgb());
            if (cache.Bmp == null || key != cache.Key)
            {
                if (cache.Bmp != null) cache.Bmp.Dispose();
                cache.Key = key;
                cache.Bmp = BuildInk(W, H, ax, cy, ra, bx, cy, rb, ink);
            }
            g.DrawImage(cache.Bmp, box.X, box.Y, W, H);

            // Number in the middle of the drop: paper-colored text if the drop is big enough, otherwise ink-colored
            Text(g, tA, numFont, ra >= 15f * s ? paper : ink, new RectangleF(box.X + ax - 70f * s, box.Y + cy - 26f * s, 140f * s, 52f * s), StringAlignment.Center);
            Text(g, tB, numFont, rb >= 15f * s ? paper : ink, new RectangleF(box.X + bx - 70f * s, box.Y + cy - 26f * s, 140f * s, 52f * s), StringAlignment.Center);

            // Callout boxes: A at the top left, B at the bottom right; leader lines point to their circles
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

        // Render the "ink field" into a bitmap with alpha: darker closer to the center, about 1 pixel of anti-aliased edge; when two drops get close their fields add up → they merge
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
