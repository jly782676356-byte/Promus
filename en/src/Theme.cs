using System;
using System.Collections.Generic;
using System.Drawing;

namespace Promus
{
    // Colors taken from Stilla's "ink and paper": almost pure monochrome; orange/red appear only when something needs attention.
    // The normal state is shown in the ink color itself (no green), so at a glance only the places where "something is wrong" have color.
    internal static class Theme
    {
        public static bool Dark = true;

        // Semantic colors (switch with Paper / Ink)
        public static Color Bg, Border, Main, Dim, Track, Warn, Bad, Hover;
        // Old names (aliases), so Panel/Line/Text/Muted keep working in the control code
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
            Head = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold);      // the one-line headline at the top of Overview
            // Signature font of Stilla's floating window: Segoe UI Black italic, used for big numbers, tags (5H/7D → RAM/VM/PF) and small English headings
            Display = new Font("Segoe UI Black", 11f, FontStyle.Italic);
            DisplaySm = new Font("Segoe UI Black", 9f, FontStyle.Italic);
            Mid = new Font("Segoe UI Black", 15f, FontStyle.Italic);
            Big = new Font("Segoe UI Black", 26f, FontStyle.Italic);
        }

        // Switch the color scheme. Returns an "old color → new color" map, used to recolor the controls that already exist.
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

        // Pressure level → color: Plenty/Normal = ink, Tight = orange, Critical = red
        public static Color Level(int lv) { return lv <= 1 ? Main : (lv == 2 ? Warn : Bad); }

        // Hard fault (paging) level
        public static int HfLevel(double hf) { return hf >= 1000 ? 3 : (hf >= 300 ? 2 : 0); }
    }
}
