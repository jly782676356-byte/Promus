using System;
using System.Collections.Generic;
using System.Drawing;

namespace Promus
{
    // 配色取自 Stilla的「墨与纸」:几乎纯单色,橙/红只在需要注意时出现。
    // 正常状态用墨色本身表示(不用绿色),这样一眼扫过去,只有"出事"的地方会有颜色。
    internal static class Theme
    {
        public static bool Dark = true;

        // 语义色(随纸色/墨底切换)
        public static Color Bg, Border, Main, Dim, Track, Warn, Bad, Hover;
        // 旧名(别名),让控件代码里的 Panel/Line/Text/Muted 继续可用
        public static Color Panel, Panel2, Line, Text, Muted, Accent, AccentDim;

        public static Font Base, Bold, Small, Display, DisplaySm, Mid, Big, Head;
        static bool inited;

        static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }
        public static Color A(int alpha, Color c) { return Color.FromArgb(alpha, c.R, c.G, c.B); }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static void InitFonts()
        {
            Base = new Font("Microsoft YaHei UI", 9f);
            Bold = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            Small = new Font("Microsoft YaHei UI", 8.25f);
            Head = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold);      // 总览顶部"一句话结论"
            // 悬浮窗的招牌字体:Segoe UI Black 斜体,用于大数字、标签(5H/7D → RAM/VM/PF)和英文小标题
            Display = new Font("Segoe UI Black", 11f, FontStyle.Italic);
            DisplaySm = new Font("Segoe UI Black", 9f, FontStyle.Italic);
            Mid = new Font("Segoe UI Black", 15f, FontStyle.Italic);
            Big = new Font("Segoe UI Black", 26f, FontStyle.Italic);
        }

        // 切换配色。返回「旧色 → 新色」映射,用来把已创建的控件整体换色。
        public static Dictionary<int, Color> Apply(bool dark)
        {
            Dictionary<int, Color> map = new Dictionary<int, Color>();
            Color[] old = { Bg, Border, Main, Dim, Track, Warn, Bad };
            if (dark)
            {
                Bg = C(14, 14, 14); Border = C(70, 70, 68); Main = C(250, 250, 248); Dim = C(150, 150, 146);
                Track = C(46, 46, 44); Warn = C(232, 72, 28); Bad = C(255, 96, 80);
            }
            else
            {
                Bg = C(250, 250, 248); Border = C(217, 217, 212); Main = C(14, 14, 14); Dim = C(110, 110, 106);
                Track = C(228, 228, 224); Warn = C(232, 72, 28); Bad = C(184, 32, 30);
            }
            Color[] nw = { Bg, Border, Main, Dim, Track, Warn, Bad };
            if (inited)
                for (int i = 0; i < old.Length; i++)
                    if (old[i].ToArgb() != nw[i].ToArgb()) map[old[i].ToArgb()] = nw[i];
            Hover = Mix(Track, Main, 0.10f);
            Panel = Bg; Panel2 = Track; Line = Border; Text = Main; Muted = Dim; Accent = Main; AccentDim = Hover;
            Dark = dark; inited = true;
            return map;
        }

        // 压力等级 → 颜色:充裕/正常 = 墨色,紧张 = 橙,危急 = 红
        public static Color Level(int lv) { return lv <= 1 ? Main : (lv == 2 ? Warn : Bad); }

        // 硬错误(换页)等级
        public static int HfLevel(double hf) { return hf >= 1000 ? 3 : (hf >= 300 ? 2 : 0); }
    }
}
