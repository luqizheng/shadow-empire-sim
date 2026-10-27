// Art.cs · 界河 · 像素资源装载
//
// 素材由美术提供（规格见 assets/ART_SPEC.md）。**在素材到位之前游戏必须能跑**，
// 所以缺图不是错误，是"还没画"—— 但也**绝不能静默**：
//
//   缺图 → 画一块洋红 + 深色描边的占位块，并在控制台把缺哪些图**列全**。
//
// 这样"跑起来了"不等于"画完了"，一眼就能看出来。

using System;
using System.Collections.Generic;
using Godot;

namespace ShadowEmpire.WarGodot
{
    internal static class Art
    {
        /// <summary>源图块边长（美术交付的 PNG 必须是这个尺寸）。</summary>
        public const int SourceTile = 16;

        /// <summary>屏幕上一个格子的边长 = 源尺寸 × 整数放大。放大必须整数，否则像素会糊。</summary>
        public const int Zoom = 1;
        public const int Tile = SourceTile * Zoom;

        private static readonly Dictionary<string, Texture2D> Cache = new();
        private static readonly HashSet<string> Reported = new();

        /// <summary>美术规格里要求的全部图。key = 逻辑名，value = res:// 路径。</summary>
        public static readonly Dictionary<string, string> Manifest = new()
        {
            // 地形
            { "tile.plain",  "res://assets/tiles/plain.png" },
            { "tile.forest", "res://assets/tiles/forest.png" },
            { "tile.hill",   "res://assets/tiles/hill.png" },
            { "tile.river",  "res://assets/tiles/river.png" },
            { "tile.ford",   "res://assets/tiles/ford.png" },
            { "tile.fort",   "res://assets/tiles/fort.png" },

            // 单位（西军配色；东军靠 modulate 换色，不另画一套）
            { "unit.rider",  "res://assets/units/rider.png" },
            { "unit.foot",   "res://assets/units/foot.png" },
            { "unit.archer", "res://assets/units/archer.png" },

            // 叠加层
            { "ui.select",   "res://assets/ui/select.png" },
            { "ui.fog",      "res://assets/ui/fog.png" },
            { "ui.question", "res://assets/ui/question.png" },
        };

        private static Font _font;

        /// <summary>按 key 取图。缺图时返回洋红占位块，并**只警告一次**。</summary>
        public static Texture2D Get(string key)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;

            Texture2D tex = null;
            if (Manifest.TryGetValue(key, out var path))
            {
                // 用 FileAccess 判存在：ResourceLoader 缺资源会往控制台刷一堆红字，噪声太大。
                if (FileAccess.FileExists(path)) tex = ResourceLoader.Load<Texture2D>(path);
            }

            if (tex == null) tex = Placeholder(key);

            Cache[key] = tex;
            return tex;
        }

        /// <summary>地形图块 → 逻辑名。</summary>
        public static string TileKey(WarCore.Tile t)
        {
            switch (t)
            {
                case WarCore.Tile.Plain: return "tile.plain";
                case WarCore.Tile.Forest: return "tile.forest";
                case WarCore.Tile.Hill: return "tile.hill";
                case WarCore.Tile.River: return "tile.river";
                case WarCore.Tile.Ford: return "tile.ford";
                case WarCore.Tile.Fort: return "tile.fort";
                default: return "tile.plain";
            }
        }

        public static string UnitKey(WarCore.UnitKind k)
        {
            switch (k)
            {
                case WarCore.UnitKind.Rider: return "unit.rider";
                case WarCore.UnitKind.Foot: return "unit.foot";
                default: return "unit.archer";
            }
        }

        // ------------------------------------------------------------------

        private static Texture2D Placeholder(string key)
        {
            if (Reported.Add(key) && !_warnedAll)
            {
                GD.Print($"[界河] 缺像素素材：{key} → 占位块。规格见 assets/ART_SPEC.md");
            }

            var img = Image.CreateEmpty(SourceTile, SourceTile, false, Image.Format.Rgba8);
            img.Fill(new Color(1f, 0f, 1f, 1f));

            // 深色描边 + 一条斜纹，让占位块一眼能和真图区分开
            var edge = new Color(0.35f, 0f, 0.35f, 1f);
            for (int i = 0; i < SourceTile; i++)
            {
                img.SetPixel(i, 0, edge);
                img.SetPixel(i, SourceTile - 1, edge);
                img.SetPixel(0, i, edge);
                img.SetPixel(SourceTile - 1, i, edge);
                img.SetPixel(i, i, edge);
            }

            return ImageTexture.CreateFromImage(img);
        }

        private static bool _warnedAll;

        /// <summary>开局时把"还缺哪些图"一次列清，而不是刷一屏。</summary>
        public static void ReportMissing()
        {
            var missing = new List<string>();
            foreach (var kv in Manifest)
                if (!FileAccess.FileExists(kv.Value)) missing.Add($"{kv.Key}  ({kv.Value})");

            if (missing.Count == 0)
            {
                GD.Print($"[界河] 像素素材齐了（{Manifest.Count} 张）。");
                _warnedAll = true;
                return;
            }

            GD.Print($"[界河] 缺 {missing.Count}/{Manifest.Count} 张素材，用洋红占位块顶上。");
            foreach (var m in missing) GD.Print("        " + m);
            GD.Print("[界河] 规格：assets/ART_SPEC.md");
            _warnedAll = true;
        }

        // ------------------------------------------------------------------

        /// <summary>
        /// HUD 字体。
        ///
        /// 优先用美术提供的 <c>assets/ui/font.ttf</c>（像素字形）；
        /// 没有就退回系统字体凑合 —— 否则中文会变成一排豆腐块。
        /// 两种情况都会**明说**，不静默。
        /// </summary>
        public static Font UiFont()
        {
            if (_font != null) return _font;

            const string custom = "res://assets/ui/font.ttf";
            if (FileAccess.FileExists(custom))
            {
                _font = ResourceLoader.Load<Font>(custom);
                GD.Print("[界河] HUD 字体：assets/ui/font.ttf");
            }
            else
            {
                var sys = new SystemFont();
                sys.FontNames = new[]
                {
                    "Microsoft YaHei UI", "Microsoft YaHei", "SimHei",
                    "Noto Sans CJK SC", "Source Han Sans SC", "sans-serif",
                };
                _font = sys;
                GD.Print("[界河] HUD 字体：系统字体兜底（非像素字形）。想要像素感就放 assets/ui/font.ttf");
            }
            return _font;
        }
    }
}
