// Ink.cs · 界河 · 显示宽度、着色、复盘快照
//
// 排版规矩：中文字符占两列，所有对齐都按**显示宽度**算，不按字符数算。

using System;
using System.Collections.Generic;
using System.Globalization;
using ShadowEmpire.Sim;
using ShadowEmpire.WarCore;

namespace ShadowEmpire.Demo.WarMap
{
    internal static class Fmt
    {
        /// <summary>显示宽度：CJK 与全角标点占两列。</summary>
        public static int Width(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int w = 0;
            for (int i = 0; i < s.Length; i++) w += IsWide(s[i]) ? 2 : 1;
            return w;
        }

        private static bool IsWide(char c)
        {
            return c >= 0x1100 && (c <= 0x115F
                || (c >= 0x2E80 && c <= 0xA4CF)
                || (c >= 0xAC00 && c <= 0xD7A3)
                || (c >= 0xF900 && c <= 0xFAFF)
                || (c >= 0xFE30 && c <= 0xFE6F)
                || (c >= 0xFF00 && c <= 0xFF60)
                || (c >= 0xFFE0 && c <= 0xFFE6));
        }

        public static string PadRight(string s, int w)
        {
            s = s ?? "";
            int pad = w - Width(s);
            return pad <= 0 ? s : s + new string(' ', pad);
        }

        public static string PadLeft(string s, int w)
        {
            s = s ?? "";
            int pad = w - Width(s);
            return pad <= 0 ? s : new string(' ', pad) + s;
        }

        public static string Num(int v) => v.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 控制台着色。输出被重定向时自动关色 —— 不是静默失效，是明确的降级路径，
    /// 否则重定向到文件时会看到满屏 ^[ 字面量。
    /// </summary>
    internal static class Ink
    {
        public static bool Enabled = true;

        private const string Esc = "[";

        public static string Of(ConsoleColor c, string s)
        {
            if (!Enabled || string.IsNullOrEmpty(s)) return s;
            return Esc + Code(c) + "m" + s + Esc + "0m";
        }

        private static string Code(ConsoleColor c)
        {
            switch (c)
            {
                case ConsoleColor.Black: return "30";
                case ConsoleColor.DarkRed: return "31";
                case ConsoleColor.DarkGreen: return "32";
                case ConsoleColor.DarkYellow: return "33";
                case ConsoleColor.DarkBlue: return "34";
                case ConsoleColor.DarkMagenta: return "35";
                case ConsoleColor.DarkCyan: return "36";
                case ConsoleColor.Gray: return "37";
                case ConsoleColor.DarkGray: return "90";
                case ConsoleColor.Red: return "91";
                case ConsoleColor.Green: return "92";
                case ConsoleColor.Yellow: return "93";
                case ConsoleColor.Blue: return "94";
                case ConsoleColor.Magenta: return "95";
                case ConsoleColor.Cyan: return "96";
                default: return "97";
            }
        }

        public static string Dim(string s) => Of(ConsoleColor.DarkGray, s);
    }
}

