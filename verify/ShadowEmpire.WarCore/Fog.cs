// Fog.cs · 界河 · 战争迷雾
//
// 这里只有**逻辑**：谁看得见哪几格、玩家听说过哪些格子。
// 「画成什么样」是前端的事（控制台画 ░░░，Godot 画半透明黑），但**判定**只有这一份。
//
// 两条铁律：
//   1. 视野判定只看**活着的己方单位**的眼睛（Sight + 视线遮挡）。
//      玩家的上帝视角不会多看一格 —— 除非他有个兵正好站在那儿。
//   2. 「听说」和「看见」是两回事。PlayerKnown 来自**情报账本**，
//      情报在路上要 1~3 刻、且会过期 —— 所以这里返回的格子里可能早就没人了。

using System;
using System.Collections.Generic;

namespace ShadowEmpire.WarCore
{
    public static class Fog
    {
        /// <summary>格子的唯一编码（用于 HashSet）。</summary>
        public static int Code(int x, int y) => y * 1000 + x;

        public static void Decode(int code, out int x, out int y)
        {
            x = code % 1000;
            y = code / 1000;
        }

        /// <summary>观察者此刻看不看得见这一格。</summary>
        public static bool Sees(GameMap map, Unit observer, int x, int y)
        {
            if (observer == null || !observer.Alive) return false;
            if (GameMap.Distance(observer.X, observer.Y, x, y) > observer.Sight) return false;
            return map.HasLineOfSight(observer.X, observer.Y, x, y);
        }

        /// <summary>玩家当前**看得见**的格子（true = 视野内）。</summary>
        public static bool[,] PlayerVisibility(Battle b)
        {
            var vis = new bool[b.Map.Width, b.Map.Height];

            for (int i = 0; i < b.AllUnits.Count; i++)
            {
                var u = b.AllUnits[i];
                if (u.Side != Side.Player || !u.Alive) continue;

                int x0 = Math.Max(0, u.X - u.Sight), x1 = Math.Min(b.Map.Width - 1, u.X + u.Sight);
                int y0 = Math.Max(0, u.Y - u.Sight), y1 = Math.Min(b.Map.Height - 1, u.Y + u.Sight);

                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        if (b.Map.HasLineOfSight(u.X, u.Y, x, y)) vis[x, y] = true;
            }
            return vis;
        }

        /// <summary>
        /// 玩家**听说过**的格子（不一定看得见，也不一定还有人）。
        /// 用来在雾里画"这里刚才好像有人"的问号。
        /// </summary>
        public static HashSet<int> PlayerKnown(Battle b)
        {
            var set = new HashSet<int>();

            for (int i = 0; i < b.AllUnits.Count; i++)
            {
                var u = b.AllUnits[i];
                if (u.Side != Side.Player || !u.Alive) continue;
                for (int c = 0; c < u.Contacts.Count; c++)
                {
                    var contact = u.Contacts[c];
                    set.Add(Code(contact.X, contact.Y));
                }
            }
            return set;
        }

        /// <summary>把玩家的敌情账本摊平成一张「格子 → 最新鲜那份情报」的表。</summary>
        public static Dictionary<int, Contact> FreshestPerTile(Battle b)
        {
            var best = new Dictionary<int, Contact>();

            for (int i = 0; i < b.AllUnits.Count; i++)
            {
                var u = b.AllUnits[i];
                if (u.Side != Side.Player || !u.Alive) continue;

                for (int c = 0; c < u.Contacts.Count; c++)
                {
                    var contact = u.Contacts[c];
                    int key = Code(contact.X, contact.Y);
                    if (best.TryGetValue(key, out var old) && old.ReportedAt >= contact.ReportedAt) continue;
                    best[key] = contact;
                }
            }
            return best;
        }
    }
}
