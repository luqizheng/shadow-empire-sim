// Fmt.cs · 煤山那一夜 · 控制台排版工具
//
// 中文控制台的两件事必须自己做，否则表格会歪：
//   1. 中日韩字符占两列，string.Length / PadRight 都按 1 列算 → 对齐全废；
//   2. 负数、置信度、态势条需要统一的小数与符号格式。
//
// 这里不引入任何第三方包，只做「显示宽度」这一件事。

using System;
using System.Text;

namespace ShadowEmpire.Demo.CoalHill
{
    internal static class Fmt
    {
        /// <summary>该码位是否为全角（显示宽度 2）。</summary>
        private static bool IsWide(char c)
        {
            int u = c;
            return (u >= 0x1100 && u <= 0x115F)     // 韩文字母
                || (u >= 0x2E80 && u <= 0x303E)     // CJK 部首 / 中日韩符号
                || (u >= 0x3041 && u <= 0x33FF)     // 假名 / CJK 兼容
                || (u >= 0x3400 && u <= 0x4DBF)     // CJK 扩展 A
                || (u >= 0x4E00 && u <= 0x9FFF)     // CJK 统一表意文字
                || (u >= 0xA000 && u <= 0xA4CF)     // 彝文
                || (u >= 0xAC00 && u <= 0xD7A3)     // 韩文音节
                || (u >= 0xF900 && u <= 0xFAFF)     // CJK 兼容表意
                || (u >= 0xFE30 && u <= 0xFE6F)     // CJK 兼容形式
                || (u >= 0xFF00 && u <= 0xFF60)     // 全角 ASCII
                || (u >= 0xFFE0 && u <= 0xFFE6);   // 全角符号
        }

        /// <summary>字符串在终端里占多少列。</summary>
        public static int Width(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int w = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    w += 2; i++; continue;
                }
                w += IsWide(s[i]) ? 2 : 1;
            }
            return w;
        }

        public static string PadRight(string s, int columns)
        {
            s = s ?? "";
            int pad = columns - Width(s);
            return pad <= 0 ? s : s + new string(' ', pad);
        }

        public static string PadLeft(string s, int columns)
        {
            s = s ?? "";
            int pad = columns - Width(s);
            return pad <= 0 ? s : new string(' ', pad) + s;
        }

        /// <summary>定宽截断（超长省略成 …）。</summary>
        public static string Cut(string s, int columns)
        {
            s = s ?? "";
            if (Width(s) <= columns) return s;
            var sb = new StringBuilder();
            int w = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int cw = IsWide(s[i]) ? 2 : 1;
                if (w + cw > columns - 1) break;
                sb.Append(s[i]);
                w += cw;
            }
            return sb.Append('…').ToString();
        }

        public static string Repeat(char c, int n)
        {
            return n <= 0 ? "" : new string(c, n);
        }

        /// <summary>0-100 的态势条。</summary>
        public static string Gauge(double value, int columns)
        {
            int v = (int)Math.Round(value);
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            int filled = (int)Math.Round(columns * v / 100.0);
            return Repeat('█', filled) + Repeat('░', columns - filled);
        }

        /// <summary>变化量：正数带 +，0 显示 ·。</summary>
        public static string Delta(double d)
        {
            if (Math.Abs(d) < 0.05) return "·";
            return (d > 0 ? "+" : "") + Math.Round(d).ToString("0");
        }

        /// <summary>中文农历日名（初一 / 十五 / 廿三 / 三十）。</summary>
        public static string LunarDay(int dayOfMonth)
        {
            string[] num = { "一", "二", "三", "四", "五", "六", "七", "八", "九" };
            if (dayOfMonth <= 10)
                return dayOfMonth == 10 ? "初十" : "初" + num[dayOfMonth - 1];
            if (dayOfMonth < 20) return "十" + num[dayOfMonth - 11];
            if (dayOfMonth == 20) return "二十";
            if (dayOfMonth < 30) return "廿" + num[dayOfMonth - 21];
            return "三十";
        }

        /// <summary>中文月名（三月 / 十一月）。</summary>
        public static string LunarMonth(int month)
        {
            string[] num = { "正", "二", "三", "四", "五", "六", "七", "八", "九", "十", "冬", "腊" };
            return num[month - 1] + "月";
        }

        /// <summary>
        /// 崇祯十七年三月十九（第 0 日）起算的日历标签。
        /// 月长 30、朔望无望 —— demo 只求读起来像那么回事，不做历法推算。
        /// </summary>
        public static string Calendar(int day)
        {
            int d = 19 + day;
            int m = 3;
            while (d > 30) { d -= 30; m++; }
            return "崇祯十七年 " + LunarMonth(m) + LunarDay(d);
        }
    }
}
