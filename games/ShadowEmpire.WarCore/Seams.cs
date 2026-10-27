// Seams.cs · 界河 · 五个接缝实现
//
// 引擎不给默认实现（S-1/S-2/S-3）。这里全部是本 demo 自己写的，一个字都不回灌引擎。
//
//   IActionTranslator  「这件事打在谁身上」—— 有真相，可以作弊（物理就该有真相）
//   IImpactResolver    「打得怎么样」—— 数值裁决
//   ITargetLookup      int id → ITarget
//   IRoutePlanner      这条消息送给谁、什么时候送到、可信度多高
//   IStrategicCadence  「本回合挂不挂起」—— 本 demo 永远返回 false
//
// ⚠ 一处刻意的用法说明：
//   ImpactEvent 没有载荷字段，而 translator 与 resolver 是调用方自己的一对。
//   本 demo 把动作载荷串塞进 ImpactEvent.Description（引擎只把它当日志文本，不解析），
//   格式固定为 "<payload>|<actorId>"。这不是推荐做法，只是让这一对接缝之间能传参，
//   而不用引入可变共享状态。

using System;
using System.Collections.Generic;
using System.Globalization;
using ShadowEmpire.Sim;

namespace ShadowEmpire.WarCore
{
    internal static class Describe
    {
        public static string Pack(string payload, int actorId)
        {
            return (payload ?? "") + "|" + actorId.ToString(CultureInfo.InvariantCulture);
        }

        public static bool TryUnpack(string description, out string payload, out int actorId)
        {
            payload = "";
            actorId = 0;
            if (description == null) return false;

            int bar = description.LastIndexOf('|');
            if (bar < 0) { payload = description; return true; }

            payload = description.Substring(0, bar);
            return int.TryParse(description.Substring(bar + 1),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out actorId);
        }
    }

    // ====================================================================
    // ① 动作 → 冲击事件
    // ====================================================================

    /// <summary>
    /// 翻译接缝。**这一步持有真相**：世界里那格子上站着谁，只有它知道。
    ///
    /// <para>
    /// AI 侧永远不许走这条路 —— AI 只能通过消息形成信念。
    /// 这是"物理全知、玩家无知"的正确分界，和真实游戏引擎一模一样。
    /// </para>
    /// </summary>
    internal sealed class BattleTranslator : IActionTranslator
    {
        private readonly Battle _battle;

        public BattleTranslator(Battle battle) { _battle = battle; }

        public ImpactEvent Translate(ResolvedAction action, WorldView view)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));

            switch (action.Schema)
            {
                case Schema.March:
                case Schema.Brace:
                case Schema.Upkeep:
                case Schema.Muster:
                    return Simple(action, SchemaToType(action.Schema));

                case Schema.Fire:
                    return TranslateFire(action);

                case Schema.Terrain:
                    return TranslateTerrain(action);

                case Schema.Climate:
                    return TranslateClimate(action);

                default:
                    throw new SimConfigurationException(
                        $"未知动作 schema '{action.Schema}' —— 引擎不解析，是本 demo 的约定写错了");
            }
        }

        private static int SchemaToType(string schema)
        {
            switch (schema)
            {
                case Schema.March: return ImpactType.March;
                case Schema.Fire: return ImpactType.Fire;
                case Schema.Brace: return ImpactType.Brace;
                case Schema.Terrain: return ImpactType.Terrain;
                case Schema.Upkeep: return ImpactType.Upkeep;
                case Schema.Muster: return ImpactType.Muster;
                default:
                    throw new SimConfigurationException($"未知动作 schema '{schema}'");
            }
        }

        private ImpactEvent Simple(ResolvedAction action, int type)
        {
            return new ImpactEvent
            {
                Type = type,
                TargetId = action.AgentId.ToString(CultureInfo.InvariantCulture),
                Description = Describe.Pack(action.Payload, action.AgentId),
                Source = SourceOf(action.AgentId),
            };
        }

        /// <summary>
        /// 开火：先在**真地图**上看那格有没有敌人。
        ///   命中 → 冲击落在敌方单位上（记录它的血与士气）
        ///   射空 → 冲击落在自己身上（记录「落空的失望」：士气 -1）
        /// 因此一次开火永远只动一个实体，字段归属永远正确。
        /// </summary>
        private ImpactEvent TranslateFire(ResolvedAction action)
        {
            if (!Payload.TryParsePoint(action.Payload, out int x, out int y))
                throw new SimConfigurationException($"fire 载荷无法解析: '{action.Payload}'");

            var shooter = _battle.FindUnit(action.AgentId);
            Side shooterSide = shooter != null ? shooter.Side : Side.Player;
            var victim = _battle.FindEnemyAt(shooterSide, x, y);

            return new ImpactEvent
            {
                Type = ImpactType.Fire,
                TargetId = (victim != null ? victim.NumberId : action.AgentId)
                    .ToString(CultureInfo.InvariantCulture),
                Description = Describe.Pack(action.Payload, action.AgentId),
                Source = shooterSide == Side.Player ? EventSource.Player : EventSource.ThirdParty,
                Intensity = shooter != null ? shooter.EffectiveAtk : 0f,
            };
        }

        private ImpactEvent TranslateTerrain(ResolvedAction action)
        {
            return new ImpactEvent
            {
                Type = ImpactType.Terrain,
                TargetId = Rules.MapAgentId.ToString(CultureInfo.InvariantCulture),
                Description = Describe.Pack(action.Payload, Rules.WorldAgentId),
                Source = EventSource.WorldAutonomy,
            };
        }

        /// <summary>
        /// 天气翻转:和地形同款的世界自治 —— 打在河界锚点上,由 resolver 写 Field.Weather。
        /// </summary>
        private ImpactEvent TranslateClimate(ResolvedAction action)
        {
            return new ImpactEvent
            {
                Type = ImpactType.Climate,
                TargetId = Rules.MapAgentId.ToString(CultureInfo.InvariantCulture),
                Description = Describe.Pack(action.Payload, Rules.WorldAgentId),
                Source = EventSource.WorldAutonomy,
            };
        }

        private EventSource SourceOf(int agentId)
        {
            var u = _battle.FindUnit(agentId);
            if (u == null) return EventSource.SimEngineTrigger;
            return u.Side == Side.Player ? EventSource.Player : EventSource.ThirdParty;
        }
    }

    // ====================================================================
    // ② 冲击 → 结算结果
    // ====================================================================

    /// <summary>
    /// 战斗与移动的全部规则。引擎不持有其中任何一条。
    /// </summary>
    internal sealed class BattleResolver : IImpactResolver
    {
        private readonly Battle _battle;

        public BattleResolver(Battle battle) { _battle = battle; }

        public ImpactResult ApplyImpact(ITarget target, ImpactEvent impact)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (impact == null) throw new ArgumentNullException(nameof(impact));

            switch (impact.Type)
            {
                case ImpactType.March: return March(target, impact);
                case ImpactType.Fire: return Fire(target, impact);
                case ImpactType.Brace: return Brace(target, impact);
                case ImpactType.Upkeep: return Upkeep(target, impact);
                case ImpactType.Muster: return Muster(target, impact);
                case ImpactType.Terrain: return Terrain(target, impact);
                case ImpactType.Climate: return Climate(target, impact);
                default:
                    throw new SimConfigurationException($"未知冲击类型 {impact.Type}");
            }
        }

        // ------------------------------------------------------------------

        /// <summary>
        /// 结算草稿。<see cref="ImpactResult.Changes"/> 的类型是
        /// <c>IReadOnlyList&lt;FieldChange&gt;</c>，没法边写边加 —— 这里持一份
        /// <see cref="List{T}"/>，方法返回时隐式转成引擎要的那个只读形状。
        /// </summary>
        private sealed class Draft
        {
            public string TargetId;
            public int Type;
            public string Verdict;
            public readonly List<FieldChange> Changes = new List<FieldChange>();

            public static implicit operator ImpactResult(Draft d)
            {
                return new ImpactResult
                {
                    TargetId = d.TargetId,
                    Type = d.Type,
                    Verdict = d.Verdict,
                    Changes = d.Changes,
                };
            }
        }

        private static Draft New(ITarget target, ImpactEvent impact)
        {
            return new Draft { TargetId = target.Id, Type = impact.Type };
        }

        // ---- 移动 ----

        private ImpactResult March(ITarget target, ImpactEvent impact)
        {
            Draft r = New(target, impact);
            var u = _battle.FindUnit(IdOf(target));
            if (!Alive(u, r)) return r;

            Describe.TryUnpack(impact.Description, out string payload, out _);
            if (!Payload.TryParseStep(payload, out int dx, out int dy))
            {
                r.Verdict = "指令无法解析";
                return r;
            }
            if (dx == 0 && dy == 0) { r.Verdict = "原地"; return r; }

            int nx = u.X + dx, ny = u.Y + dy;
            if (!_battle.Map.Walkable(nx, ny)) { r.Verdict = "→(" + nx + "," + ny + ") 不可通行"; return r; }
            if (_battle.OccupiedByOther(u, nx, ny)) { r.Verdict = "→(" + nx + "," + ny + ") 有人"; return r; }

            int bx = u.X, by = u.Y;
            u.X = nx;
            u.Y = ny;

            r.Changes.Add(new FieldChange(Field.X, bx, nx));
            r.Changes.Add(new FieldChange(Field.Y, by, ny));
            r.Verdict = "(" + bx + "," + by + ") → (" + nx + "," + ny + ")";
            return r;
        }

        // ---- 开火 ----

        private ImpactResult Fire(ITarget target, ImpactEvent impact)
        {
            Draft r = New(target, impact);
            Describe.TryUnpack(impact.Description, out string payload, out int actorId);
            if (!Payload.TryParsePoint(payload, out int x, out int y))
            {
                r.Verdict = "指令无法解析";
                return r;
            }

            var shooter = _battle.FindUnit(actorId);
            if (!Alive(shooter, r)) return r;

            var victim = _battle.FindEnemyAt(shooter.Side, x, y);
            string arrow = "→(" + x + "," + y + ")";

            if (victim == null)
            {
                // 射空：打不中会掉士气 —— 雾里盲射是有代价的。
                // 而且「我在那格开了一枪，那里没人」本身就是情报：把它从信念里划掉。
                shooter.Forget(x, y);

                int smb = shooter.Morale, sma = Rules.ClampMorale(smb - 1);
                shooter.Morale = sma;
                r.Changes.Add(new FieldChange(Field.Morale, smb, sma));
                r.Verdict = arrow + " 射空";
                return r;
            }

            int dist = GameMap.Distance(shooter.X, shooter.Y, x, y);
            if (dist > shooter.Range)
            {
                r.Verdict = arrow + " 超出射程";
                return r;
            }

            // 分域随机：按攻击方租用，长期持有。加一个单位不扰动别人的序列。
            int roll = _battle.CombatStream(shooter.NumberId).NextInt(-1, 3);   // [-1, 3)
            // 弓弦怕潮更怕冻 —— 天候修正表在 ClimateRules(内容,不进引擎)。
            int atk = shooter.EffectiveAtk + ClimateRules.AtkPenalty(shooter.Kind, _battle.Climate.Current);
            int dmg = Math.Max(1, atk - victim.Def / 2 + roll);
            if (victim.Kind == UnitKind.Rider && victim.Side != shooter.Side) dmg += 1; // 骑兵追打骑兵略狠

            int hb = victim.Hp, ha = Math.Max(0, victim.Hp - dmg);
            int mb = victim.Morale, ma = Rules.ClampMorale(mb - 6);   // 见血伤士气
            victim.Hp = ha;
            victim.Morale = ma;
            if (ha <= 0) _battle.Kill(victim);

            r.Changes.Add(new FieldChange(Field.Hp, hb, ha));
            r.Changes.Add(new FieldChange(Field.Morale, mb, ma));
            r.Verdict = arrow + " 命中 " + victim.Name + " 伤 " + dmg + (ha <= 0 ? " · 溃灭" : "");
            return r;
        }

        // ---- 整备 ----

        private ImpactResult Brace(ITarget target, ImpactEvent impact)
        {
            Draft r = New(target, impact);
            var u = _battle.FindUnit(IdOf(target));
            if (!Alive(u, r)) return r;
            if (u.Routed) { r.Verdict = "已溃散"; return r; }

            int mb = u.Morale, ma = Rules.ClampMorale(mb + Rules.MoraleBrace);
            u.Morale = ma;
            r.Changes.Add(new FieldChange(Field.Morale, mb, ma));
            r.Verdict = "整备 士气 " + mb + " → " + ma;
            return r;
        }

        // ---- 补给与士气漂移（每 tick 一次，只在真的变了时才入史）----

        private ImpactResult Upkeep(ITarget target, ImpactEvent impact)
        {
            Draft r = New(target, impact);
            var u = _battle.FindUnit(IdOf(target));
            if (!Alive(u, r)) return r;

            int sb = u.Supply, mb = u.Morale;

            // 冬季/雪天离砦衰减加倍(封野) —— 表在 ClimateRules,和 QueueUpkeep 的预检必须同源。
            int supplyDelta = _battle.OnOwnFort(u)
                ? Rules.SupplyOnFort
                : ClimateRules.OffFortDelta(_battle.Climate.Season, _battle.Climate.Current);
            u.Supply = Rules.ClampSupply(u.Supply + supplyDelta);

            if (u.Supply <= 0) u.Morale = Rules.ClampMorale(u.Morale + Rules.MoraleStarving);
            else if (_battle.UnderPressure(u)) u.Morale = Rules.ClampMorale(u.Morale + Rules.MoraleUnderPressure);

            if (u.Morale <= 0 && !u.Routed)
            {
                u.Routed = true;
                r.Changes.Add(new FieldChange(Field.Routed, 0f, 1f));
                r.Verdict = "全线崩溃";
                return r;
            }

            // 溃兵退回自家砦就在伤兵营里 —— 士气回到能站着打线的程度。
            // 追杀溃兵因此有意义：追的人不追，逃的人就能重整旗鼓。
            if (u.Routed && _battle.OnOwnFort(u))
            {
                u.Routed = false;
                u.Morale = Rules.ClampMorale(Math.Max(u.Morale, 40));
                r.Changes.Add(new FieldChange(Field.Routed, 1f, 0f));
                r.Changes.Add(new FieldChange(Field.Morale, mb, u.Morale));
                r.Verdict = "退回砦中重整";
                return r;
            }

            if (u.Supply != sb) r.Changes.Add(new FieldChange(Field.Supply, sb, u.Supply));
            if (u.Morale != mb) r.Changes.Add(new FieldChange(Field.Morale, mb, u.Morale));

            r.Verdict = r.Changes.Count == 0
                ? "无变化"
                : "补给 " + sb + "→" + u.Supply + " 士气 " + mb + "→" + u.Morale;
            return r;
        }

        // ---- 援军入场 ----

        /// <summary>
        /// 新单位由世界自治造出来（调用方的对象，引擎不持有单位）。
        /// 这一步把它的初始状态**逐字段写进 append-only 世界史**，
        /// 于是战后复盘能从历史里认出这支部队 —— 不需要另存一份录像。
        /// </summary>
        private ImpactResult Muster(ITarget target, ImpactEvent impact)
        {
            Draft r = New(target, impact);
            var u = _battle.FindUnit(IdOf(target));
            if (u == null) { r.Verdict = "援军无处落脚"; return r; }

            r.Changes.Add(new FieldChange(Field.Kind, 0f, (int)u.Kind));
            r.Changes.Add(new FieldChange(Field.Hp, 0f, u.Hp));
            r.Changes.Add(new FieldChange(Field.Morale, 0f, u.Morale));
            r.Changes.Add(new FieldChange(Field.Supply, 0f, u.Supply));
            r.Changes.Add(new FieldChange(Field.X, 0f, u.X));
            r.Changes.Add(new FieldChange(Field.Y, 0f, u.Y));

            r.Verdict = u.Side.Name() + " 援军 " + u.Name + "（" + u.Kind.Full() + "）入战场";
            return r;
        }

        // ---- 世界自治：地形变更 ----

        private ImpactResult Terrain(ITarget target, ImpactEvent impact)
        {
            Draft r = New(target, impact);
            Describe.TryUnpack(impact.Description, out string payload, out _);
            if (!Payload.TryParseTile(payload, out int x, out int y, out int ordinal))
            {
                r.Verdict = "地形指令无法解析";
                return r;
            }

            var map = _battle.Map;
            Tile before = map.At(x, y);
            Tile after = (Tile)ordinal;
            if (before == after) { r.Verdict = "地形未变"; return r; }

            map.Set(x, y, after);
            r.Changes.Add(new FieldChange(Field.TileAt(x, y), (int)before, (int)after));
            r.Verdict = "(" + x + "," + y + ") " + Tiles.Name(before) + " → " + Tiles.Name(after);
            return r;
        }

        // ---- 世界自治：天气翻转 ----

        /// <summary>
        /// 天气打在锚点(900)上，字段 <c>entities.900.weather</c>，复盘据此还原天色。
        /// before 取 <c>Climate.Committed</c>（已入史的值）—— 考虑期先变天，结算期史才追上，
        /// 同一 tick 内对齐。与 Terrain 一样：没变就不写行。
        /// </summary>
        private ImpactResult Climate(ITarget target, ImpactEvent impact)
        {
            Draft r = New(target, impact);
            Describe.TryUnpack(impact.Description, out string payload, out _);
            if (!Payload.TryParseWeather(payload, out WeatherKind next))
            {
                r.Verdict = "天气指令无法解析";
                return r;
            }

            WeatherKind before = _battle.Climate.Committed;
            if (next == before) { r.Verdict = "天气未变"; return r; }

            _battle.Climate.Commit(next);
            r.Changes.Add(new FieldChange(Field.Weather, (int)before, (int)next));
            r.Verdict = "天色 " + before.Name() + " → " + next.Name();
            return r;
        }

        // ------------------------------------------------------------------

        private static int IdOf(ITarget target)
        {
            return int.Parse(target.Id, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        private bool Alive(Unit u, Draft r)
        {
            if (u == null) { r.Verdict = "目标不存在"; return false; }
            if (!u.Alive) { r.Verdict = u.Name + " 已不存在"; return false; }
            return true;
        }
    }

    // ====================================================================
    // ③ int id → ITarget
    // ====================================================================

    internal sealed class UnitLookup : ITargetLookup
    {
        private readonly Battle _battle;

        public UnitLookup(Battle battle) { _battle = battle; }

        public ITarget Get(int agentId)
        {
            if (agentId == Rules.MapAgentId) return _battle.Anchor;
            return _battle.FindUnit(agentId);
        }
    }

    // ====================================================================
    // ④ 消息路由：谁该知道这件事，什么时候知道，有多可信
    // ====================================================================

    /// <summary>
    /// 战场的消息路由。**这里就是「战争迷雾」的全部机制**。
    ///
    /// <list type="bullet">
    ///   <item>目击者立刻知道（延迟 0）</item>
    ///   <item>同侧其他人按 <c>dispatch</c> 分域流延迟 1~3 刻得知</item>
    ///   <item>相邻目击 = High，远距离目击 = Medium（可信度 = 来源离得多近）</item>
    /// </list>
    ///
    /// 报告在路上那几刻，敌人已经动了 —— 整个战棋的张力就在这里。
    /// </summary>
    internal sealed class BattleRouter : IRoutePlanner
    {
        public const string KindContact = "contact";
        public const string KindAutonomy = "autonomy";

        private readonly Battle _battle;
        private readonly InFlightQueue _inFlight;

        public BattleRouter(Battle battle, InFlightQueue inFlight)
        {
            _battle = battle;
            _inFlight = inFlight;
        }

        public IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));

            var from = _battle.FindUnit(envelope.From);

            // 世界自治事件 / 无来源触发：全图所有活着的单位都知道。
            if (envelope.Kind == KindAutonomy || from == null)
            {
                var all = new List<RoutedRecipient>();
                foreach (var u in _battle.LiveUnits())
                    all.Add(new RoutedRecipient(u.NumberId, envelope.IssuedAt, TrustLevel.High));
                all.Sort((a, b) => a.To.CompareTo(b.To));
                return all;
            }

            // 目击报告：只有**同侧**收。
            var recipients = new List<RoutedRecipient>();
            foreach (var mate in _battle.LiveUnitsOf(from.Side))
            {
                if (mate.NumberId == from.NumberId)
                {
                    recipients.Add(new RoutedRecipient(mate.NumberId, envelope.IssuedAt, envelope.Trust));
                    continue;
                }

                // NextInt 是半开区间 [min, max)，想要含 3 就得写 4。
                int delay = _battle.DispatchStream(from.NumberId)
                    .NextInt(Rules.ReportDelayMin, Rules.ReportDelayMax + 1);
                recipients.Add(new RoutedRecipient(mate.NumberId, envelope.IssuedAt + delay, envelope.Trust));
            }

            recipients.Sort((a, b) => a.To.CompareTo(b.To));
            return recipients;
        }

        public IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view)
        {
            return _inFlight.Pull(recipient, at);
        }
    }

    // ====================================================================
    // ⑤ 节奏：允不允许挂起
    // ====================================================================

    /// <summary>
    /// <b>本 demo 的停战条款在这里被永久否定。</b>
    ///
    /// <para>
    /// 引擎的挂起点只有 <c>SimLoop.SuspendForCouncil()</c> 一个，而它只由本接口授权。
    /// 这里永远返回 <c>false</c> —— 于是「暂停」在这套代码里<b>不存在</b>，
    /// 不是被禁用，是压根没写。
    /// </para>
    /// </summary>
    internal sealed class NeverSuspend : IStrategicCadence
    {
        private readonly Battle _battle;

        public NeverSuspend(Battle battle) { _battle = battle; }

        public int StrategicIntervalTicks => Rules.TurnLength;

        public bool IsPlayerSuspended(int tick) => false;

        public bool ShouldRunStrategic(int agentId, WorldView view) => false;

        public bool IsStrategicTick(int tick) => false;
    }
}
