// Pal.cs · 界河 · 调色板
//
// 像素风的颜色要**少而准**。这里一共 9 个色，全局只用这些。
// 阵营靠色相分（西 = 青，东 = 红），状态靠明度分（生亮、溃暗）。
// 单位图只画一套（西军配色），东军用 modulate 换色 —— 美术工作量直接减半。

using Godot;

namespace ShadowEmpire.WarGodot
{
    internal static class Pal
    {
        public static readonly Color Ink = new("1b1d21");       // 描边/最深的字
        public static readonly Color Night = new("23262c");     // 面板底
        public static readonly Color Panel = new("2f333b");     // 面板边
        public static readonly Color Text = new("d6d3cd");      // 正文
        public static readonly Color TextDim = new("7d818a");   // 次要信息
        public static readonly Color West = new("6fb7c4");     // 西军
        public static readonly Color East = new("c4574f");     // 东军
        public static readonly Color Good = new("8aab6a");     // 涨 / 正面
        public static readonly Color Warn = new("d2a24c");     // 警告 / 界河自治
        public static readonly Color Bad = new("a03c36");      // 跌 / 溃散

        public static Color Side(WarCore.Side s) => s == WarCore.Side.Player ? West : East;

        /// <summary>血条颜色：满血绿、见底红。</summary>
        public static Color Hp(float ratio) =>
            ratio > 0.5f ? Good : ratio > 0.25f ? Warn : Bad;

        /// <summary>透明度：活着 1，溃散 0.45（"还在但不算数"）。</summary>
        public static float Alpha(WarCore.Unit u) => u.Alive ? (u.Routed ? 0.45f : 1f) : 0f;
    }
}
