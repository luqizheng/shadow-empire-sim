// Replay.cs · 界河 · 复盘快照（纯逻辑，不含渲染）
//
// 「战后复盘」不需要录像文件：把 append-only 世界史里的 StateChangedFact
// 从头叠一遍，地图就回来了。之所以叠得回去，靠三件事：
//   1. 引擎保证事实只增不改（硬约束 3）；
//   2. 路径形如 entities.<id>.<field>，键名由**调用方**定义；
//   3. 值以 f32 **位模式**装在 PayloadRef.ContentId 里，引擎不解释这个数。
//
// 这份折叠属于模拟侧（它是"从史读回状态"），不属于任何前端 —— 所以放在 WarCore，
// 控制台和 Godot 共用同一份实现。

using System;
using System.Collections.Generic;
using System.Globalization;
using ShadowEmpire.Sim;

namespace ShadowEmpire.WarCore
{
    /// <summary>复盘用的单位快照（只被历史折叠写，不参与模拟）。</summary>
    public sealed class ReplayUnit
    {
        public int Id;
        public string Name;
        public Side Side;
        public UnitKind Kind;
        public int X, Y;
        public int Hp, Morale, Supply;
        public bool Alive;
    }

    /// <summary>
    /// 把世界史里的一条 <c>StateChangedFact</c> 叠到快照上。
    ///
    /// <para>
    /// 这就是「战后复盘」的全部实现：没有录像文件，只有一条 append-only 的事实流。
    /// 引擎保证事实只增不改、路径形如 <c>entities.&lt;id&gt;.&lt;field&gt;</c>、
    /// 值以 f32 位模式装在 <c>PayloadRef.ContentId</c> 里 —— 三件事凑齐，地图就能叠回去。
    /// </para>
    /// </summary>
    public sealed class ReplayState
    {
        public readonly GameMap Map;
        public readonly Dictionary<int, ReplayUnit> Units = new Dictionary<int, ReplayUnit>();

        /// <summary>复盘到某一刻时的天色 —— 天气打在锚点 900 上，全图一份。</summary>
        public WeatherKind Weather = WeatherKind.Clear;

        public ReplayState(GameMap map) { Map = map; }

        public void Put(int id, ReplayUnit u)
        {
            u.Id = id;
            Units[id] = u;
        }

        public ReplayUnit At(int x, int y)
        {
            foreach (var u in Units.Values)
                if (u.Alive && u.X == x && u.Y == y) return u;
            return null;
        }

        /// <summary>路径形如 <c>entities.7.hp</c> / <c>entities.900.tile_11_4</c>。</summary>
        public void Apply(string path, PayloadRef value)
        {
            if (path == null || !path.StartsWith("entities.", StringComparison.Ordinal)) return;
            string rest = path.Substring("entities.".Length);
            int dot = rest.IndexOf('.');
            if (dot < 0) return;

            int id;
            if (!int.TryParse(rest.Substring(0, dot), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out id)) return;

            string field = rest.Substring(dot + 1);
            float v = ReadF32(value);

            if (field.StartsWith("tile_", StringComparison.Ordinal))
            {
                var parts = field.Substring(5).Split('_');
                if (parts.Length != 2) return;
                int tx, ty;
                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out tx)) return;
                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ty)) return;
                Map.Set(tx, ty, (Tile)(int)v);
                return;
            }

            // 天气打在锚点(900)上 —— 不是单位，别给它造 ReplayUnit。
            if (field == Field.Weather)
            {
                Weather = (WeatherKind)(int)v;
                return;
            }

            ReplayUnit u;
            if (!Units.TryGetValue(id, out u))
            {
                // 援军：第一条事实是它的兵种 —— id 段位顺带告诉我们它属于哪一方。
                u = new ReplayUnit
                {
                    Id = id,
                    Side = id < 50 ? Side.Player : Side.Enemy,
                    Name = "?",
                    Kind = UnitKind.Foot,
                    Alive = true,
                };
                Units[id] = u;
            }

            switch (field)
            {
                case Field.Kind: u.Kind = (UnitKind)(int)v; break;
                case Field.Hp:
                    u.Hp = (int)v;
                    // 血空即亡。引擎只记「血变成了 0」，不记「这个单位没了」——
                    // 死亡是本 demo 的判定，而它完全可从事实流里推出来。
                    if (u.Hp <= 0) u.Alive = false;
                    break;
                case Field.Morale: u.Morale = (int)v; break;
                case Field.Supply: u.Supply = (int)v; break;
                case Field.X: u.X = (int)v; break;
                case Field.Y: u.Y = (int)v; break;
                case Field.Routed: u.Alive = v == 0f; break;
            }
        }

        /// <summary>
        /// ImpactPipeline 把 f32 的**位模式**装进 ContentId（引擎不解释这个数值）。
        /// 这里无损地转回来 —— 复盘与当时看到的世界逐位一致。
        /// </summary>
        private static float ReadF32(PayloadRef p)
        {
            return BitConverter.Int32BitsToSingle(unchecked((int)p.ContentId));
        }
    }
}