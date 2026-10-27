// BoardView.cs · 界河 · 战场
//
// 一格 16x16 源图，整数放大到 32px。绘制顺序即**信息量顺序**，从下往上：
//
//     地形 → 雾 → "听说有人"的问号 → 敌军 → 我军 → 选中框 → 血条/士气
//
// 规矩只有一条：**画出来的东西，玩家就该真的知道**。
// 视野外的敌人不画，视野外的地形压雾，"听说"的格子画问号而不是敌人。

using System;
using System.Collections.Generic;
using Godot;
using ShadowEmpire.WarCore;
using Side = ShadowEmpire.WarCore.Side;

namespace ShadowEmpire.WarGodot
{
    public partial class BoardView : Node2D
    {
        public Battle Sim;
        public int SelectedNumberId = -1;

        /// <summary>本 tick 的移动插值：unitId → (fromX, fromY, toX, toY)。</summary>
        public Dictionary<int, int[]> Anims = new();

        /// <summary>插值进度 0~1。1 = 已完全落在新格子。</summary>
        public float Alpha = 1f;

        /// <summary>刚发生的战果：unitId → 短提示（"命中"/"溃灭"…），画在单位头顶。</summary>
        public Dictionary<int, string> Flashes = new();

        private bool[,] _vis;
        private HashSet<int> _known;
        private Dictionary<int, Contact> _freshest;

        public override void _Draw()
        {
            if (Sim == null) return;

            _vis = Fog.PlayerVisibility(Sim);
            _known = Fog.PlayerKnown(Sim);
            _freshest = Fog.FreshestPerTile(Sim);

            int w = Sim.Map.Width, h = Sim.Map.Height;

            // 1) 地形 + 雾
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var rect = new Rect2(x * Art.Tile, y * Art.Tile, Art.Tile, Art.Tile);
                    bool seen = _vis[x, y];

                    if (seen)
                    {
                        DrawTextureRect(Art.Get(Art.TileKey(Sim.Map.At(x, y))), rect, false);
                    }
                    else
                    {
                        // 视野外：地形压暗到 25% —— 玩家知道那边有地形，但看不清
                        DrawTextureRect(Art.Get(Art.TileKey(Sim.Map.At(x, y))), rect, false,
                            new Color(1f, 1f, 1f, 0.25f));
                        DrawTextureRect(Art.Get("ui.fog"), rect, false, new Color(0, 0, 0, 0.55f));
                    }
                }
            }

            // 2) 视野外但"听说过"的格子 → 问号
            var q = Art.Get("ui.question");
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (_vis[x, y]) continue;
                    if (!_known.Contains(Fog.Code(x, y))) continue;
                    DrawTextureRect(q, new Rect2(x * Art.Tile, y * Art.Tile, Art.Tile, Art.Tile),
                        false, new Color(1f, 1f, 1f, 0.5f));
                }
            }

            // 3) 单位 —— 东军先画（我军压在上面）
            foreach (var u in Sim.AllUnits)
            {
                if (u.Side != Side.Enemy) continue;
                if (!u.Alive) continue;
                if (!IsKnownToPlayer(u)) continue;
                DrawUnit(u);
            }
            foreach (var u in Sim.AllUnits)
            {
                if (u.Side != Side.Player || !u.Alive) continue;
                DrawUnit(u);
            }

            // 4) 格子坐标尺（每 5 格一条淡线，方便口头报坐标："11,4 渡口那块"）
            for (int x = 0; x <= w; x += 5)
                DrawLine(new Vector2(x * Art.Tile, 0), new Vector2(x * Art.Tile, h * Art.Tile),
                    new Color(1, 1, 1, 0.07f), 1f);
            for (int y = 0; y <= h; y += 5)
                DrawLine(new Vector2(0, y * Art.Tile), new Vector2(w * Art.Tile, y * Art.Tile),
                    new Color(1, 1, 1, 0.07f), 1f);
        }

        private void DrawUnit(Unit u)
        {
            int px, py;
            Pos(u, out px, out py);

            var rect = new Rect2(px, py, Art.Tile, Art.Tile);
            var mod = new Color(1, 1, 1, Pal.Alpha(u));

            // 东军 = 西军贴图换色（美术只画一套）
            if (u.Side == Side.Enemy)
                mod *= new Color(1.9f, 0.75f, 0.7f, 1f);

            DrawTextureRect(Art.Get(Art.UnitKey(u.Kind)), rect, false, mod);

            // 选中框：只给玩家的兵
            if (u.Side == Side.Player && u.NumberId == SelectedNumberId)
                DrawTextureRect(Art.Get("ui.select"),
                    new Rect2(px - 1, py - 1, Art.Tile + 2, Art.Tile + 2), false);

            // 血条：敌方只在看得见时画（看得见才有意义）
            bool bars = u.Side == Side.Player || IsKnownToPlayer(u);
            if (bars && u.Hp > 0)
            {
                float max = u.Kind.Hp();
                float ratio = Mathf.Clamp((float)u.Hp / max, 0f, 1f);

                var bg = new Rect2(px + 2, py + Art.Tile - 5, Art.Tile - 4, 3);
                DrawRect(bg, new Color(0, 0, 0, 0.65f));
                DrawRect(new Rect2(bg.Position, new Vector2(bg.Size.X * ratio, bg.Size.Y)),
                    Pal.Hp(ratio));
            }

            // 溃散标记：一眼看出这个兵已经不算数了
            if (u.Routed)
            {
                var r = new Rect2(px + Art.Tile - 7, py - 3, 6, 6);
                DrawRect(r, Pal.Bad);
            }

            // 战果浮字
            if (Flashes.TryGetValue(u.NumberId, out var text) && !string.IsNullOrEmpty(text))
            {
                DrawString(Art.UiFont(),
                    new Vector2(px + Art.Tile + 2, py + Art.Tile - 2),
                    text, HorizontalAlignment.Left, -1, 8, Pal.Text);
            }
        }

        /// <summary>单位该画在哪（含本 tick 移动插值）。</summary>
        private void Pos(Unit u, out int px, out int py)
        {
            float fx = u.X, fy = u.Y;

            if (Anims.TryGetValue(u.NumberId, out var a))
            {
                fx = Mathf.Lerp(a[0], a[2], Alpha);
                fy = Mathf.Lerp(a[1], a[3], Alpha);
            }
            px = Mathf.RoundToInt(fx * Art.Tile);
            py = Mathf.RoundToInt(fy * Art.Tile);
        }

        private bool IsKnownToPlayer(Unit u)
        {
            if (u.Side == Side.Player) return true;
            if (_vis == null) return false;
            if (u.X < 0 || u.Y < 0 || u.X >= _vis.GetLength(0) || u.Y >= _vis.GetLength(1)) return false;
            return _vis[u.X, u.Y];
        }

        // ------------------------------------------------------------------
        // 命中测试
        // ------------------------------------------------------------------

        public bool TryPickTile(Vector2 local, out int x, out int y)
        {
            x = Mathf.FloorToInt(local.X / Art.Tile);
            y = Mathf.FloorToInt(local.Y / Art.Tile);
            return Sim != null && Sim.Map.InBounds(x, y);
        }

        public Unit UnitAt(int x, int y)
        {
            if (Sim == null) return null;
            for (int i = 0; i < Sim.AllUnits.Count; i++)
            {
                var u = Sim.AllUnits[i];
                if (u.Alive && u.X == x && u.Y == y) return u;
            }
            return null;
        }
    }
}
