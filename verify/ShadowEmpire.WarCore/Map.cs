// Map.cs · 界河 · 地形网格
//
// 引擎里没有任何空间概念（rg "Position|Coordinate|Grid" → 0 命中）：
// 坐标、地形、通行、视野视野……全是调用方自己的事。本文件是那份"自己的事"。
//
// 关键约定：
//   * 地图是**可变的** —— 渡口会淤塞、河水会上涨。世界不等人。
//   * 地图上没有任何"部署点"概念，出生位置写在 Deployment 里。

using System;
using System.Text;

namespace ShadowEmpire.WarCore
{
    /// <summary>地形。全部是调用方词汇，引擎不认识任何一个。</summary>
    public enum Tile
    {
        Plain = 0,   // 平
        Forest = 1,  // 林
        Hill = 2,    // 丘
        River = 3,   // 河
        Ford = 4,    // 渡
        Fort = 5,    // 砦
    }

    public static class Tiles
    {
        public static bool Walkable(Tile t) => t != Tile.River;

        /// <summary>踏过一格要几 tick 的移动力（1 = 一步）。</summary>
        public static int Cost(Tile t) => t == Tile.Hill ? 2 : 1;

        /// <summary>林子挡视线。</summary>
        public static bool BlocksSight(Tile t) => t == Tile.Forest;

        public static string Name(Tile t)
        {
            switch (t)
            {
                case Tile.Plain: return "平";
                case Tile.Forest: return "林";
                case Tile.Hill: return "丘";
                case Tile.River: return "河";
                case Tile.Ford: return "渡";
                case Tile.Fort: return "砦";
                default: return "?";
            }
        }

        /// <summary>地图底图上的单色字符（无单位时显示）。</summary>
        public static char Glyph(Tile t)
        {
            switch (t)
            {
                case Tile.Plain: return '·';
                case Tile.Forest: return '♣';
                case Tile.Hill: return '▲';
                case Tile.River: return '≈';
                case Tile.Ford: return '≡';
                case Tile.Fort: return '⌂';
                default: return '?';
            }
        }
    }

    /// <summary>
    /// 战场地图。注意它是**可变**的 —— 这是"地图同时演进"的载体。
    /// </summary>
    public sealed class GameMap
    {
        public readonly int Width;
        public readonly int Height;
        private readonly Tile[] _tiles;

        public GameMap(int width, int height)
        {
            Width = width;
            Height = height;
            _tiles = new Tile[width * height];
        }

        public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

        private int Index(int x, int y) => y * Width + x;

        public Tile At(int x, int y) => InBounds(x, y) ? _tiles[Index(x, y)] : Tile.River;

        public void Set(int x, int y, Tile t)
        {
            if (!InBounds(x, y)) throw new ArgumentOutOfRangeException(nameof(x), $"({x},{y}) 不在地图上");
            _tiles[Index(x, y)] = t;
        }

        /// <summary>切比雪夫距离（八方向等距）。</summary>
        public static int Distance(int ax, int ay, int bx, int by)
        {
            return Math.Max(Math.Abs(ax - bx), Math.Abs(ay - by));
        }

        /// <summary>
        /// 视线：两格之间若只隔着林子则互相看不见。
        /// 用最简单的切比雪夫步进 —— 够用，且不会引出「斜穿林子」的争议。
        /// </summary>
        public bool HasLineOfSight(int ax, int ay, int bx, int by)
        {
            int dx = Math.Sign(bx - ax);
            int dy = Math.Sign(by - ay);
            int steps = Distance(ax, ay, bx, by);
            if (steps <= 1) return true;

            int x = ax, y = ay;
            for (int i = 1; i < steps; i++)
            {
                x += dx;
                y += dy;
                if (Tiles.BlocksSight(At(x, y))) return false;
            }
            return true;
        }

        public bool Walkable(int x, int y) => InBounds(x, y) && Tiles.Walkable(At(x, y));

        /// <summary>某方所有的砦（补给点）坐标。</summary>
        public void ForEachFort(Action<int, int> visit)
        {
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    if (At(x, y) == Tile.Fort) visit(x, y);
        }

        // ------------------------------------------------------------------
        // 布阵：中间一条河，河上一处渡口，两侧各一座砦。
        // 全部由种子无关的固定布局给出 —— 地形是"这一局的战场"，不是随机的。
        // ------------------------------------------------------------------

        public static GameMap Build(int width, int height)
        {
            var map = new GameMap(width, height);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    map.Set(x, y, Tile.Plain);

            int river = width / 2;
            for (int y = 0; y < height; y++) map.Set(river, y, Tile.River);
            map.Set(river, height / 2, Tile.Ford);

            // 砦：两岸各一座，距河三格
            map.Set(2, height / 2 - 1, Tile.Fort);
            map.Set(width - 3, height / 2 - 1, Tile.Fort);

            // 地形点缀：林与丘。刻意不对称 —— 地图不是镜像的。
            int[] forests = { 4, 7, 14, 17 };
            int[] forestRows = { 0, 1, 2, 3 };
            for (int i = 0; i < forests.Length && i < forestRows.Length; i++)
                map.Set(forests[i], forestRows[i], Tile.Forest);

            int[] hills = { 5, 16 };
            int[] hillRows = { height - 2, height - 2 };
            for (int i = 0; i < hills.Length && i < hillRows.Length; i++)
                map.Set(hills[i], hillRows[i], Tile.Hill);

            return map;
        }

        public string DumpLegend()
        {
            var sb = new StringBuilder();
            sb.Append("地形  ").Append('·').Append("平  ")
              .Append('♣').Append("林(挡视线)  ")
              .Append('▲').Append("丘(慢)  ")
              .Append('≈').Append("河(不可通行)  ")
              .Append('≡').Append("渡  ")
              .Append('⌂').Append("砦(补给)");
            return sb.ToString();
        }
    }
}
