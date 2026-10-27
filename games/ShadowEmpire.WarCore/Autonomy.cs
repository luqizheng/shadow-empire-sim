// Autonomy.cs · 界河 · 世界自治
//
// 「地图是同时演进的」这句话的全部实现就在这个文件里。
//
// 渡口会淤、河道会开、援军会到 —— 这些事情**不取决于谁在输入、谁在等**。
// 它们在每一个 tick 的固定相位上发生，和双方的订单进同一个结算批次。
//
// 淤不淤、开不开，如今**跟着季走**（夏汛关渡多，冬枯开渡多）——
// 概率表在 ClimateRules。这是气候系统 v1 接管的第一条水文。
//
// 换句话说：即使玩家什么都不做，这张地图也在变。玩家没有"停止世界"这个选项，
// 因为选项从来没被写过。

using System;
using ShadowEmpire.Sim;

namespace ShadowEmpire.WarCore
{
    internal sealed class Autonomy
    {
        private readonly Battle _battle;
        private readonly SimRNG _rng;

        private int _nextAt;
        private int _musterTurn;

        /// <summary>这一 tick 发生了什么世界事件（给渲染层用）。</summary>
        public string LastEvent { get; private set; } = "";

        public Autonomy(Battle battle, int seed)
        {
            _battle = battle;
            _rng = new SimRNG(seed, "world.autonomy");
            _nextAt = 6;
        }

        public void Consider()
        {
            LastEvent = "";
            if (_battle.Tick < _nextAt) return;

            Fire();

            // 间隔也走分域流 —— 同种子必得同一串事件时刻。
            _nextAt = _battle.Tick + 10 + _rng.NextInt(0, 8);
        }

        private void Fire()
        {
            // 水文跟着季走：夏汛关渡多，冬枯开渡多。权重表在 ClimateRules —— 内容，不进引擎。
            // 仍只掷一次：同一次 Fire 的熵消耗数不变，流的可复现性照旧。
            ClimateRules.FordWeights(_battle.Climate.Season,
                out int closeW, out int openW, out int musterW);

            int roll = _rng.NextInt(0, closeW + openW + musterW);
            if (roll < closeW) FordCloses();
            else if (roll < closeW + openW) FordOpens();
            else Muster();
        }

        // ---- 渡口淤塞：界河断流，两军只能隔水相望 ----

        private void FordCloses()
        {
            int river = _battle.Map.Width / 2;
            for (int y = 0; y < _battle.Map.Height; y++)
            {
                if (_battle.Map.At(river, y) != Tile.Ford) continue;

                _battle.QueueAnchor(Schema.Terrain, Payload.Tile(river, y, Tile.River));
                LastEvent = "界河淤塞 —— (" + river + "," + y + ") 渡口没了";
                return;
            }
            LastEvent = "界河无事";
        }

        // ---- 河开新渡：战线又通了 ----

        private void FordOpens()
        {
            int river = _battle.Map.Width / 2;
            int y = _rng.NextInt(0, _battle.Map.Height);

            // 别开在已经有渡口的行上，也别开在砦旁边（会堵住补给线）
            for (int tryCount = 0; tryCount < _battle.Map.Height; tryCount++)
            {
                if (_battle.Map.At(river, y) == Tile.River && _battle.Map.Walkable(2, y))
                {
                    _battle.QueueAnchor(Schema.Terrain, Payload.Tile(river, y, Tile.Ford));
                    LastEvent = "水势稍退 —— (" + river + "," + y + ") 可以涉渡了";
                    return;
                }
                y = (y + 1) % _battle.Map.Height;
            }
            LastEvent = "界河无事";
        }

        // ---- 援军 ----

        private void Muster()
        {
            // 轮流给 —— 别让一方单方面滚雪球
            Side side = (_musterTurn++ % 2) == 0 ? Side.Player : Side.Enemy;
            if (!_battle.HasReserve(side)) side = side.Other();
            if (!_battle.HasReserve(side)) { LastEvent = "两军都已无兵可调"; return; }

            var reserve = _battle.TakeReserve(side);
            if (reserve == null) { LastEvent = "两军都已无兵可调"; return; }

            if (!_battle.ReviveReserve(reserve))
            {
                _battle.GiveBackReserve(side, reserve);
                LastEvent = "援军挤不进路口";
                return;
            }

            _battle.Queue(reserve, Schema.Muster, "");
            LastEvent = side.Name() + " 援军 " + reserve.Name + "（" + reserve.Kind.Full() + "）到场";
        }
    }
}
