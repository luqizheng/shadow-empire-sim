// Units.cs · 界河 · 单位、私有信念账本、IAgent 实现
//
// ⚠ 一个要点（引擎文档反复强调的）：IAgent 与 ITarget 是**两个正交切面**，不能合并。
//   * Unit      : ITarget —— 引擎只读它的 string Id（冲击目标、听众引用）
//   * UnitAgent : IAgent   —— 引擎主动回调的行为体（int Id、感知入口、意图入口）
// 二者指向同一批单位，但形状不同，所以是两个类。

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.WarCore
{
    public enum Side
    {
        Player = 0,
        Enemy = 1,
    }

    public static class Sides
    {
        public static Side Other(this Side s) => s == Side.Player ? Side.Enemy : Side.Player;

        public static string Name(this Side s) => s == Side.Player ? "西军" : "东军";

        public static ConsoleColor Color(this Side s)
            => s == Side.Player ? ConsoleColor.Cyan : ConsoleColor.Red;
    }

    public enum UnitKind
    {
        Rider = 0,   // 骑兵
        Foot = 1,    // 步兵
        Archer = 2,  // 弩手
    }

    public static class Kinds
    {
        public static string Name(this UnitKind k)
        {
            switch (k)
            {
                case UnitKind.Rider: return "骑";
                case UnitKind.Foot: return "卒";
                default: return "弩";
            }
        }

        public static string Full(this UnitKind k)
        {
            switch (k)
            {
                case UnitKind.Rider: return "骑兵";
                case UnitKind.Foot: return "步兵";
                default: return "弩手";
            }
        }

        public static int Hp(this UnitKind k)
            => k == UnitKind.Rider ? 34 : (k == UnitKind.Foot ? 40 : 26);

        public static int Atk(this UnitKind k)
            => k == UnitKind.Rider ? 8 : (k == UnitKind.Foot ? 6 : 7);

        public static int Def(this UnitKind k)
            => k == UnitKind.Rider ? 4 : (k == UnitKind.Foot ? 6 : 2);

        /// <summary>视野半径（切比雪夫格）。</summary>
        public static int Sight(this UnitKind k)
            => k == UnitKind.Rider ? 4 : (k == UnitKind.Foot ? 3 : 5);

        /// <summary>每 tick 走几格。</summary>
        public static int Speed(this UnitKind k) => k == UnitKind.Rider ? 2 : 1;

        /// <summary>射程（格）。</summary>
        public static int Range(this UnitKind k) => k == UnitKind.Archer ? 3 : 1;

        /// <summary>目击时对方能看出的大致实力档（0 弱 / 1 中 / 2 强）。</summary>
        public static int Band(this UnitKind k)
            => k == UnitKind.Rider ? 2 : (k == UnitKind.Foot ? 1 : 1);
    }

    /// <summary>一条目击报告 —— 注意它记的是「某处」，不是「某单位」。</summary>
    public struct Contact
    {
        public int X;
        public int Y;
        public int Band;
        public int ReportedAt;    // 报告抵达的 tick
        public TrustLevel Trust; // 相邻目击 = High，远距离 = Medium
        public int Reporter;     // 目击者单位 id

        public int Age(int tick) => tick - ReportedAt;

        public bool IsFresh(int tick) => Age(tick) <= Rules.FreshTicks;
    }

    /// <summary>
    /// 一个单位。<b>物理真相</b> —— 引擎的结算与复盘看它，AI 看不见它。
    /// </summary>
    public sealed class Unit : ITarget
    {
        public readonly int NumberId;
        public readonly string Name;
        public readonly Side Side;
        public readonly UnitKind Kind;

        public int X, Y;
        public int Hp;
        public int Morale;
        public int Supply;
        public bool Alive;
        public bool Routed;

        /// <summary>玩家单位由键盘驱动；AI 单位由 TickIntent 驱动。</summary>
        public bool HumanControlled;

        /// <summary>玩家的持续指令：每 tick 兑现一次。空格把它清零。</summary>
        public string StanceSchema = Schema.Brace;
        public string StancePayload = "";

        /// <summary>这个单位的**私有信念** —— 它只知道别人告诉它的。</summary>
        public readonly List<Contact> Contacts = new List<Contact>();

        /// <summary>本 tick 是否已提交过动作（一单位一动作，保证双方同批同量）。</summary>
        public bool ActedThisTick;

        /// <summary>
        /// 最近感到的天候 —— 气候广播抵达时更新。
        /// 天气影响的是物理结算（规则读侧立刻生效），「感到」走消息、晚一刻。
        /// v1 只记录：给将来「按体感行军」的 AI 留口，不驱动行为。
        /// </summary>
        public WeatherKind Felt = WeatherKind.Clear;
        public int FeltAtTick = -1;

        public Unit(int id, string name, Side side, UnitKind kind, int x, int y)
        {
            NumberId = id;
            Name = name;
            Side = side;
            Kind = kind;
            X = x;
            Y = y;
            HomeX = x;
            HomeY = y;
            Hp = kind.Hp();
            Morale = Rules.MaxMorale;
            Supply = Rules.MaxSupply;
            Alive = true;
        }

        /// <summary>出生点（也是溃兵往回跑的地方）。</summary>
        public int HomeX;
        public int HomeY;

        // ITarget 只有 string Id 一个成员。必须是**数字串** ——
        // ImpactPipeline.ResolveTarget 只做 int.TryParse 再走 ITargetLookup。
        public string Id => NumberId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public int Atk => Kind.Atk();
        public int Def => Kind.Def();
        public int Sight => Kind.Sight();
        public int Speed => Kind.Speed();
        public int Range => Kind.Range();

        /// <summary>拖后腿的残兵：血少时打不动人，也更容易崩。</summary>
        public int EffectiveAtk => Alive && !Routed ? Math.Max(1, Atk * Hp / Kind.Hp()) : 0;

        public void ClearContacts()
        {
            Contacts.Clear();
        }

        /// <summary>记下一次目击（同格同档覆盖，越新越真）。</summary>
        public void Note(int x, int y, int band, int tick, TrustLevel trust, int reporter)
        {
            for (int i = 0; i < Contacts.Count; i++)
            {
                var c = Contacts[i];
                if (c.X != x || c.Y != y) continue;

                // Contact 是 struct：不能就地改 List[i] 的字段，得取出来改好再写回。
                c.Band = band;
                c.ReportedAt = tick;
                c.Trust = trust;
                c.Reporter = reporter;
                Contacts[i] = c;
                return;
            }

            Contacts.Add(new Contact
            {
                X = x,
                Y = y,
                Band = band,
                ReportedAt = tick,
                Trust = trust,
                Reporter = reporter,
            });
        }

        /// <summary>「我朝那格开了一枪，那里没有人」—— 这本身就是情报，把它忘掉。</summary>
        public void Forget(int x, int y)
        {
            for (int i = Contacts.Count - 1; i >= 0; i--)
                if (Contacts[i].X == x && Contacts[i].Y == y) Contacts.RemoveAt(i);
        }

        /// <summary>
        /// 挑一条「够新、在射程内」的敌情。同带并列时取更近的，再同则取坐标序 —— 全序，不靠插入序。
        ///
        /// <para>
        /// 站在自己脚下的「敌情」直接忽略：那条报告准是过时的（那格以前有敌人，
        /// 现在自己站在上面）。不忽略的话，单位会对着自己脚下反复开火，
        /// 或者原地发呆到天荒地老。
        /// </para>
        /// </summary>
        public bool TryPickTarget(int tick, int cx, int cy, int range, out Contact pick)
        {
            pick = default(Contact);
            bool found = false;

            for (int i = 0; i < Contacts.Count; i++)
            {
                var c = Contacts[i];
                if (!c.IsFresh(tick)) continue;
                if (c.X == cx && c.Y == cy) continue;
                int d = GameMap.Distance(cx, cy, c.X, c.Y);
                if (d > range) continue;

                if (!found || Better(c, pick, d, cx, cy))
                {
                    pick = c;
                    found = true;
                }
            }
            return found;
        }

        private static bool Better(Contact a, Contact b, int da, int cx, int cy)
        {
            int byAge = a.ReportedAt - b.ReportedAt;
            if (byAge != 0) return byAge > 0;              // 新的情报优先
            if (da != GameMap.Distance(cx, cy, b.X, b.Y)) return da < GameMap.Distance(cx, cy, b.X, b.Y);
            if (a.X != b.X) return a.X < b.X;
            return a.Y < b.Y;
        }
    }

    /// <summary>
    /// 「河界」伪目标 —— 地形变更打到它身上，好让世界自治也能进 append-only 世界史。
    /// </summary>
    public sealed class WorldAnchor : ITarget
    {
        public string Id => Rules.MapAgentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 单位的<b>行为切面</b>：引擎主动回调它。
    ///
    /// <para>
    /// 纪律：<see cref="OnPerception"/> 是它更新信念的<b>唯一</b>入口。
    /// 它拿不到 <see cref="GameMap"/> 的全图，也拿不到敌方单位的真实坐标。
    /// </para>
    /// </summary>
    public sealed class UnitAgent : IAgent
    {
        private readonly Battle _battle;
        private readonly Unit _unit;

        public UnitAgent(Battle battle, Unit unit)
        {
            _battle = battle;
            _unit = unit;
            Catalog = new BehaviorCatalog();
            Catalog.Add();

            // 分域流：按单位租用，长期持有，构造时不消耗熵。
            RngStream = new SimRNG(battle.Seed, "agent." + unit.NumberId + ".contact");
        }

        public Unit Unit => _unit;

        public BehaviorCatalog Catalog { get; private set; }

        public SimRNG RngStream { get; private set; }

        public int Id => _unit.NumberId;

        /// <summary>
        /// 感知入口 —— 只有消息能到这儿。
        ///
        /// <para>
        /// ⚠ 本 demo 走的是 <c>EventRouter</c> / <c>InFlightQueue</c> 那一套，
        /// 它的信封类型是 <c>MessageEnvelope</c>；而 <c>PerceptionEvent.Message</c>
        /// 的类型属于 <c>MessageBus</c> 那一套（另一条管道），两者不通用。
        /// 引擎把 <c>PerceptionEvent.Payload</c> 声明成 <c>object</c>
        /// 正是为了留这种余地 —— 本 demo 把信封放进 <c>Payload</c>，两边都能收。
        /// </para>
        /// </summary>
        public void OnPerception(PerceptionEvent evt)
        {
            if (evt == null) return;
            Deliver(evt.Payload as MessageEnvelope, evt.Tick);
        }

        /// <summary>
        /// 收到一份投递副本 —— 这是它更新信念的<b>唯一</b>入口。
        /// 它拿不到全图，也拿不到敌方单位的真实坐标。
        /// </summary>
        public void Deliver(MessageEnvelope env, int tick)
        {
            if (env == null) return;

            if (Payload.TryUnpackContact(env.Payload, out int x, out int y, out int band))
            {
                _unit.Note(x, y, band, tick, env.Trust, env.From);
                return;
            }

            // 气候广播：全员可感。不认识的载荷照旧不理会 —— 信念入口只收认识的东西。
            if (Payload.TryUnpackWeather(env.Payload, out WeatherKind w))
            {
                _unit.Felt = w;
                _unit.FeltAtTick = tick;
            }
        }

        /// <summary>
        /// 意图入口 —— 只看私有信念，绝不看真相。
        /// 玩家单位在这里什么都不做：它们的订单来自键盘，且必须由人下。
        /// </summary>
        public void TickIntent(int tick)
        {
            if (_unit.HumanControlled) return;
            if (!_unit.Alive) return;
            if (_unit.ActedThisTick) return;

            int cx = _unit.X, cy = _unit.Y;

            // ① 溃散的兵**只顾回跑** —— 不再瞄准任何人。
            //    溃了还站桩输出，等于把士气惩罚白送给对手。
            if (_unit.Routed)
            {
                int hx = _battle.HomeEdgeX(_unit.Side);
                for (int step = 0; step < _unit.Speed; step++)
                {
                    if (hx == _unit.X && cy == _unit.Y) break;
                    if (!StepToward(_unit, hx, cy)) break;
                }
                if (!_unit.ActedThisTick) _battle.Queue(_unit, Schema.Brace, "");
                return;
            }

            // ② 射程内有够新的敌情 → 开火。注意：朝**格子**打，不朝单位打。
            //    每刻只放一枪 —— 打多枪没有额外收益，却会让它看不清战场。
            Contact pick;
            if (_unit.TryPickTarget(tick, cx, cy, _unit.Range, out pick))
            {
                _battle.Queue(_unit, Schema.Fire, Payload.Step(pick.X, pick.Y));
                return;
            }

            // ③ 推进：每刻最多走 Speed 格（骑兵 2，步兵/弩手 1）。双方一样。
            int gx, gy;
            _battle.GoalTile(_unit, tick, out gx, out gy);

            for (int step = 0; step < _unit.Speed; step++)
            {
                if (gx == _unit.X && gy == _unit.Y) break;
                if (!StepToward(_unit, gx, gy)) break;
            }

            // 哪儿也去不了 —— 原地整备回气。
            if (!_unit.ActedThisTick) _battle.Queue(_unit, Schema.Brace, "");
        }

        private bool StepToward(Unit u, int gx, int gy)
        {
            int dx = Math.Sign(gx - u.X);
            int dy = Math.Sign(gy - u.Y);

            // 先行走距离大的那一轴；被挡则改走另一轴；都堵死就放弃这一格。
            if (Math.Abs(gx - u.X) >= Math.Abs(gy - u.Y))
            {
                if (TryStep(u, dx, dy)) return true;
                if (TryStep(u, dx, 0)) return true;
                if (TryStep(u, 0, dy)) return true;
            }
            else
            {
                if (TryStep(u, dx, dy)) return true;
                if (TryStep(u, 0, dy)) return true;
                if (TryStep(u, dx, 0)) return true;
            }
            return false;
        }

        private bool TryStep(Unit u, int dx, int dy)
        {
            if (dx == 0 && dy == 0) return false;
            if (!_battle.Map.Walkable(u.X + dx, u.Y + dy)) return false;
            if (_battle.OccupiedByOther(u, u.X + dx, u.Y + dy)) return false;
            _battle.Queue(u, Schema.March, Payload.Step(dx, dy));
            return true;
        }
    }
}
