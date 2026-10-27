// Battle.cs · 界河 · 引擎装配与 tick 主循环
//
// 这个文件是整场战斗的骨架，也是本 demo 想讲的那三件事的落点：
//
//   ① 世界时钟永不停止 —— Step() 是唯一的推进入口，代码里没有任何暂停分支。
//   ② 回合 = 输入权窗口 —— TurnOf(tick) 只是给键盘看的，不是给世界看的。
//   ③ 双方同批结算   —— 玩家的订单和 AI 的订单进同一个 ActionSubmitter，
//                        由 ImpactPipeline 按 (seq, agentId, schema) 全序结算。
//
// 引擎负责 / 本 demo 负责的分界，逐条写在 README 里。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ShadowEmpire.Sim;

namespace ShadowEmpire.WarCore
{
    public enum Outcome
    {
        Undecided = 0,
        PlayerWins = 1,
        EnemyWins = 2,
        Stalemate = 3,
    }

    public sealed class Battle
    {
        // ------------------------------------------------------------------
        // 状态
        // ------------------------------------------------------------------

        public readonly int Seed;
        public readonly GameMap Map;
        public readonly WorldAnchor Anchor = new WorldAnchor();

        private readonly List<Unit> _units = new List<Unit>();
        private readonly List<UnitAgent> _agents = new List<UnitAgent>();
        private readonly Dictionary<int, UnitAgent> _agentByUnit = new Dictionary<int, UnitAgent>();

        private readonly Dictionary<int, SimRNG> _combatStreams = new Dictionary<int, SimRNG>();
        private readonly Dictionary<int, SimRNG> _dispatchStreams = new Dictionary<int, SimRNG>();
        private readonly Dictionary<long, int> _lastReport = new Dictionary<long, int>();

        private readonly int[] _brokenSince = new int[2];
        private readonly Side[] _sideOrder = { Side.Player, Side.Enemy };
        private readonly List<int[]> _forts = new List<int[]>();
        private bool _fortFound;

        // ---- 引擎组件 ----
        private readonly SimWorld _world;
        private readonly InFlightQueue _inFlight;
        private readonly BattleRouter _router;
        private readonly EventRouter _eventRouter;
        private readonly AgentRegistry _registry;
        private readonly ActionSubmitter _submitter;
        private readonly ImpactPipeline _impact;
        private readonly SimLoop _loop;
        private readonly Autonomy _autonomy;
        private readonly Climate _climate;

        private int _actionSeq;
        private int _killCount;

        public Outcome Result = Outcome.Undecided;
        public string ResultLine = "";
        public int EndTick = -1;

        public int Tick => _world.CurrentTick;

        /// <summary>西军是否由人指挥。<c>--auto</c> / <c>--verify</c> 下为 false。</summary>
        public readonly bool HumanPlayer;

        /// <summary>回合序号 —— **仅用于决定键盘此刻收不收输入**。</summary>
        public int Turn => Tick / Rules.TurnLength;

        /// <summary>这一 tick 是不是玩家的输入窗口。</summary>
        public bool PlayerHasInput => (Tick / Rules.TurnLength) % 2 == 0;

        /// <summary>本 tick 结算出的事实条数（给渲染与统计用）。</summary>
        public int LastBatchActions { get; private set; }

        public int LastBatchDelivered { get; private set; }

        /// <summary>本 tick 世界自己干了什么（没有则为空串）。</summary>
        public string WorldEvent => _autonomy.LastEvent;

        /// <summary>当季 —— tick 的纯函数（80 刻一季，320 刻恰一年）。</summary>
        public Season Season => _climate.Season;

        /// <summary>当前天气（物理真相，规则读侧立刻生效）。</summary>
        public WeatherKind WeatherNow => _climate.Current;

        /// <summary>本 tick 天候变了什么（没有则为空串）。</summary>
        public string ClimateEvent => _climate.LastEvent;

        /// <summary>气候状态机 —— 同程序集的接缝与自治读它,外部只看上面三个投影。</summary>
        internal Climate Climate => _climate;

        // ------------------------------------------------------------------
        // 装配
        // ------------------------------------------------------------------

        public Battle(int seed, int width = 22, int height = 8, bool humanPlayer = true)
        {
            Seed = seed;
            HumanPlayer = humanPlayer;
            Map = GameMap.Build(width, height);

            // ---- 先摆兵，再装引擎：引擎的 AgentRegistry 要求 id 唯一 ----
            Deploy(new Unit(1, "甲", Side.Player, UnitKind.Rider, 1, 2));
            Deploy(new Unit(2, "乙", Side.Player, UnitKind.Foot, 1, 4));
            Deploy(new Unit(3, "丙", Side.Player, UnitKind.Archer, 2, 2));
            Deploy(new Unit(4, "丁", Side.Player, UnitKind.Rider, 2, 4));

            Deploy(new Unit(101, "戊", Side.Enemy, UnitKind.Archer, width - 2, 2));
            Deploy(new Unit(102, "己", Side.Enemy, UnitKind.Foot, width - 2, 4));
            Deploy(new Unit(103, "庚", Side.Enemy, UnitKind.Rider, width - 3, 2));
            Deploy(new Unit(104, "辛", Side.Enemy, UnitKind.Archer, width - 3, 4));

            // 后备单位一开始就不存在（Alive=false）。它们照样登记进 AgentRegistry ——
            // 注册表是装配期一次定下的（防 LLM 候选在 tick 中漂移），援军到场时不允许临时插人。
            _reserves[0].Add(Deploy(new Unit(5, "壬", Side.Player, UnitKind.Foot, 0, 1), active: false));
            _reserves[0].Add(Deploy(new Unit(6, "癸", Side.Player, UnitKind.Archer, 0, 6), active: false));
            _reserves[1].Add(Deploy(new Unit(105, "子", Side.Enemy, UnitKind.Rider, width - 1, 1), active: false));
            _reserves[1].Add(Deploy(new Unit(106, "丑", Side.Enemy, UnitKind.Foot, width - 1, 6), active: false));
            // ---- 引擎最小装配（README「最小装配」一节的形状）----
            _world = new SimWorld(seed);
            _inFlight = new InFlightQueue(_world);
            _router = new BattleRouter(this, _inFlight);
            _eventRouter = new EventRouter(_world, _inFlight, _router, seed);

            _submitter = new ActionSubmitter();
            _impact = new ImpactPipeline(_world, new BattleTranslator(this), new BattleResolver(this),
                                          new UnitLookup(this));
            _registry = new AgentRegistry(_agents, new DefaultSimLoopConfig());
            _autonomy = new Autonomy(this, seed);
            _climate = new Climate(this, seed);

            // 本 demo 自己驱动「意图」阶段（AI 要读私有信念，不能读引擎的薄视图），
            // 所以不注册任何 IAiDriver；SimLoop 只被用来跑 Routing / Impact / Decay 三段。
            _loop = new SimLoop(
                world: _world,
                router: _eventRouter,
                registry: _registry,
                submitter: _submitter,
                perceptionCache: new TickScopedViewCache(),
                cadence: new NeverSuspend(this),     // ← 永远不挂起
                strategic: null,                      // 无战略层：单机战棋不需要 LLM
                drivers: new Dictionary<int, IAiDriver>(),
                impact: _impact);

            for (int i = 0; i < _sideOrder.Length; i++) _brokenSince[i] = -1;
        }

        private Unit Deploy(Unit u, bool active = true)
        {
            u.Alive = active;
            _units.Add(u);
            u.HumanControlled = u.Side == Side.Player && HumanPlayer;
            var agent = new UnitAgent(this, u);
            _agents.Add(agent);
            _agentByUnit[u.NumberId] = agent;
            return u;
        }

        private readonly List<Unit>[] _reserves = { new List<Unit>(), new List<Unit>() };

        /// <summary>某方还有没有没上过场的后备。</summary>
        public bool HasReserve(Side side) => _reserves[side == Side.Player ? 0 : 1].Count > 0;

        /// <summary>援军到场。位置挑一个空着的出生点邻格。</summary>
        public bool ReviveReserve(Unit u)
        {
            if (u == null || u.Alive) return false;

            u.Alive = true;
            u.Routed = false;
            u.Hp = u.Kind.Hp();
            u.Morale = Rules.MaxMorale;
            u.Supply = Rules.MaxSupply;
            u.ClearContacts();
            u.X = u.HomeX;
            u.Y = u.HomeY;

            if (!OccupiedByOther(u, u.X, u.Y)) return true;

            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = u.HomeX + dx, ny = u.HomeY + dy;
                    if (!Map.Walkable(nx, ny) || OccupiedByOther(u, nx, ny)) continue;
                    u.X = nx;
                    u.Y = ny;
                    return true;
                }
            }

            u.Alive = false;   // 没位子就不入场 —— 不静默塞进墙里
            return false;
        }

        // ------------------------------------------------------------------
        // 随机流：按用途分域，长期持有
        // ------------------------------------------------------------------

        public SimRNG CombatStream(int attackerId)
        {
            SimRNG r;
            if (!_combatStreams.TryGetValue(attackerId, out r))
            {
                r = new SimRNG(Seed, "combat.attacker." + attackerId);
                _combatStreams[attackerId] = r;   // 长期持有 —— 重建即破坏可复现性
            }
            return r;
        }

        public SimRNG DispatchStream(int spotterId)
        {
            SimRNG r;
            if (!_dispatchStreams.TryGetValue(spotterId, out r))
            {
                r = new SimRNG(Seed, "dispatch.spotter." + spotterId);
                _dispatchStreams[spotterId] = r;
            }
            return r;
        }

        // ------------------------------------------------------------------
        // 查询
        // ------------------------------------------------------------------

        public IReadOnlyList<Unit> AllUnits => _units;

        public Unit FindUnit(int id)
        {
            for (int i = 0; i < _units.Count; i++)
                if (_units[i].NumberId == id) return _units[i];
            return null;
        }

        public UnitAgent FindAgent(int id)
        {
            UnitAgent a;
            return _agentByUnit.TryGetValue(id, out a) ? a : null;
        }

        /// <summary>活着的单位，按 id 升序（稳定序，不依赖插入序）。</summary>
        public List<Unit> LiveUnits()
        {
            var list = new List<Unit>();
            for (int i = 0; i < _units.Count; i++)
                if (_units[i].Alive) list.Add(_units[i]);
            list.Sort((a, b) => a.NumberId.CompareTo(b.NumberId));
            return list;
        }

        public List<Unit> LiveUnitsOf(Side side)
        {
            var list = LiveUnits();
            list.RemoveAll(u => u.Side != side);
            return list;
        }

        public int AliveCount(Side side)
        {
            int n = 0;
            for (int i = 0; i < _units.Count; i++)
                if (_units[i].Alive && _units[i].Side == side) n++;
            return n;
        }

        public Unit FindEnemyAt(Side side, int x, int y)
        {
            Side foe = side.Other();
            for (int i = 0; i < _units.Count; i++)
            {
                var u = _units[i];
                if (u.Alive && u.Side == foe && u.X == x && u.Y == y) return u;
            }
            return null;
        }

        public bool OccupiedByOther(Unit unit, int x, int y)
        {
            for (int i = 0; i < _units.Count; i++)
            {
                var u = _units[i];
                if (!u.Alive || u == unit) continue;
                if (u.X == x && u.Y == y) return true;
            }
            return false;
        }

        public int UnderPressureCount(Unit unit)
        {
            Side foe = unit.Side.Other();
            int n = 0;
            for (int i = 0; i < _units.Count; i++)
            {
                var u = _units[i];
                if (!u.Alive || u.Side != foe) continue;
                if (GameMap.Distance(u.X, u.Y, unit.X, unit.Y) <= 1) n++;
            }
            return n;
        }

        public bool UnderPressure(Unit unit) => UnderPressureCount(unit) > 0;

        public int HomeEdgeX(Side side) => side == Side.Player ? 1 : Map.Width - 2;

        /// <summary>某方的砦坐标。第一次调用时扫图记住（地形会变，砦不会）。</summary>
        public void FortOf(Side side, out int x, out int y)
        {
            if (!_fortFound)
            {
                _forts.Clear();
                Map.ForEachFort((fx, fy) => _forts.Add(new int[] { fx, fy }));
                _forts.Sort((a, b) => a[0].CompareTo(b[0]));
                _fortFound = true;
            }

            if (_forts.Count == 0) { x = HomeEdgeX(side); y = Map.Height / 2; return; }
            int index = side == Side.Player ? 0 : (_forts.Count - 1);
            x = _forts[index][0];
            y = _forts[index][1];
        }

        public bool OnOwnFort(Unit unit)
        {
            int fx, fy;
            FortOf(unit.Side, out fx, out fy);
            return GameMap.Distance(unit.X, unit.Y, fx, fy) <= 1;
        }

        public void Kill(Unit unit)
        {
            if (!unit.Alive) return;
            unit.Alive = false;
            unit.Routed = true;
            unit.ClearContacts();
            _killCount++;
        }

        // ------------------------------------------------------------------
        // 订单
        // ------------------------------------------------------------------

        /// <summary>
        /// 唯一的下单入口 —— **玩家的订单和 AI 的订单从这里进同一个队列**。
        /// 谁先谁后不由提交顺序决定，由 (seq, agentId, schema) 的全序决定（引擎负责）。
        /// </summary>
        public void Queue(Unit unit, string schema, string payload)
        {
            if (unit == null || !unit.Alive) return;
            unit.ActedThisTick = true;
            _submitter.Submit(new ResolvedAction
            {
                ActionId = ++_actionSeq,
                AgentId = unit.NumberId,
                Schema = schema,
                Payload = payload ?? "",
            });
        }

        /// <summary>取一支还没上过场的后备（取走即离队，放不进来要还回去）。</summary>
        public Unit TakeReserve(Side side)
        {
            var list = _reserves[side == Side.Player ? 0 : 1];
            if (list.Count == 0) return null;
            Unit u = list[0];
            list.RemoveAt(0);
            return u;
        }

        public void GiveBackReserve(Side side, Unit u)
        {
            _reserves[side == Side.Player ? 0 : 1].Insert(0, u);
        }

        /// <summary>世界自己下的订单 —— 走同一个队列，和玩家、AI 挤在同一个批次里。</summary>
        public void QueueAnchor(string schema, string payload)
        {
            _submitter.Submit(new ResolvedAction
            {
                ActionId = ++_actionSeq,
                AgentId = Rules.WorldAgentId,
                Schema = schema,
                Payload = payload ?? "",
            });
        }

        /// <summary>
        /// 天气广播 —— 走引擎消息管（<c>KindAutonomy</c> 全图广播，High 可信度，下一刻送达）。
        /// 「感到天变了」和「天变了」差一刻，与目击报告的时差同构。
        /// 全灭时没有收件人，<c>EventRouter.Send</c> 会抛错 —— 天还在变，但没人需要知道。
        /// </summary>
        internal void AnnounceWeather(WeatherKind w)
        {
            if (LiveUnits().Count == 0) return;
            _eventRouter.Send(Rules.WorldAgentId, BattleRouter.KindAutonomy,
                Payload.PackWeather(w), TrustLevel.High, CauseRef.None);
        }

        // ------------------------------------------------------------------
        // 主循环 —— 唯一的推进入口。**这里没有 if (paused)。**
        // ------------------------------------------------------------------

        public void Step()
        {
            int tick = Tick;

            for (int i = 0; i < _units.Count; i++) _units[i].ActedThisTick = false;

            // ① 路由 —— 引擎：按稳定序把到期消息交给主体
            var delivered = _loop.RunRouting(tick);
            LastBatchDelivered = 0;
            foreach (var kvp in delivered)
            {
                LastBatchDelivered += kvp.Value.Count;
                var agent = FindAgent(kvp.Key);
                if (agent == null) continue;

                foreach (var env in kvp.Value)
                {
                    // 这里不需要调用方自己去重：EventRouter.Deliver 有投递台账，
                    // 每份副本 (MessageId, RecipientId) 至多交付一次。
                    // 感知入口 —— 这是主体更新信念的唯一通道。
                    // 走 IAgent.OnPerception（把信封放在 Payload 里），而不是直接调 Deliver。
                    agent.OnPerception(new PerceptionEvent { Tick = tick, Payload = env });
                }
            }

            // ② 察觉 —— 物理全知的眼睛。看见不等于知道：要发消息，消息要走路。
            Observe(tick);

            // ③ 世界自治 —— 天先变，水文跟着季走；然后地形自己变、援军自己到。跟谁在输入无关。
            _climate.Consider();
            _autonomy.Consider();

            // ④ 意图 —— AI 只看私有信念；玩家单位兑现自己那条「持续指令」。
            for (int i = 0; i < _agents.Count; i++) _agents[i].TickIntent(tick);
            ApplyPlayerStances();

            // ⑤ 补给与士气漂移 —— 变了才入史，不变就不占事实表
            QueueUpkeep();

            // ⑥ 影响 —— 全部订单（玩家 / AI / 世界）**在同一批**里结算
            var batch = _loop.RunImpact();
            LastBatchActions = batch.Count;

            // ⑦ 衰变 —— 引擎推进 tick
            _loop.RunDecay();

            CheckOutcome();
        }

        /// <summary>
        /// 目击 → 报告。走引擎的消息路径，所以报告会有延迟、会有可信度差异，
        /// 而报告在路上那几 tick，被看见的那个单位已经动了。
        /// </summary>
        private void Observe(int tick)
        {
            var observers = LiveUnits();
            for (int oi = 0; oi < observers.Count; oi++)
            {
                var obs = observers[oi];
                Side foeSide = obs.Side.Other();
                var foes = LiveUnitsOf(foeSide);

            for (int fi = 0; fi < foes.Count; fi++)
            {
                var foe = foes[fi];
                int d = GameMap.Distance(obs.X, obs.Y, foe.X, foe.Y);
                // 雨雪蔽目 —— 视野修正在 ClimateRules,最低 1(贴脸总看得见)。
                int sight = Math.Max(1, obs.Sight - ClimateRules.SightPenalty(_climate.Current));
                if (d > sight) continue;
                    if (!Map.HasLineOfSight(obs.X, obs.Y, foe.X, foe.Y)) continue;

                    long key = ((long)obs.NumberId << 40) | ((long)foe.X << 20) | (long)foe.Y;
                    int last;
                    if (_lastReport.TryGetValue(key, out last) && tick - last < 4) continue;
                    _lastReport[key] = tick;

                    var trust = d <= 1 ? TrustLevel.High : TrustLevel.Medium;
                    _eventRouter.Send(obs.NumberId, BattleRouter.KindContact,
                        Payload.PackContact(foe.X, foe.Y, foe.Kind.Band()), trust, CauseRef.None);
                }
            }
        }

        /// <summary>
        /// 玩家的「持续指令」每 tick 兑现一次 —— **包括对方回合**。
        /// 回合只管能不能改指令，不管指令生不生效。否则对方回合就是白送的先手。
        /// </summary>
        private void ApplyPlayerStances()
        {
            for (int i = 0; i < _units.Count; i++)
            {
                var u = _units[i];
                if (!u.HumanControlled || !u.Alive) continue;

                // 推进按兵种的每刻步数兑现；其余动作一刻一放。玩家和 AI 同一条规则。
                int times = u.StanceSchema == Schema.March ? Math.Max(1, u.Speed) : 1;
                for (int k = 0; k < times; k++) Queue(u, u.StanceSchema, u.StancePayload);
            }
        }

        private void QueueUpkeep()
        {
            for (int i = 0; i < _units.Count; i++)
            {
                var u = _units[i];
                if (!u.Alive) continue;

                int before = u.Supply;
                // 和 resolver 的 Upkeep 分支必须同源 —— 两处各算各的就会"预检说变、结算说没变"。
                int delta = OnOwnFort(u)
                    ? Rules.SupplyOnFort
                    : ClimateRules.OffFortDelta(_climate.Season, _climate.Current);
                if (Rules.ClampSupply(u.Supply + delta) != u.Supply) Queue(u, Schema.Upkeep, "");
            }
        }

        // ------------------------------------------------------------------
        // AI 的目标格
        // ------------------------------------------------------------------

        /// <summary>
        /// 决定一个单位往哪走。**只用它自己的 Contacts**，不看真相。
        /// </summary>
        public void GoalTile(Unit unit, int tick, out int gx, out int gy)
        {
            // ① 快崩或断补给 → 回自家砦
            if (unit.Morale < 35 || unit.Supply < 25)
            {
                FortOf(unit.Side, out gx, out gy);
                return;
            }

            // ② 情报里挑最新鲜的一条。
            //    过时的也认 —— 宁可扑空，不可发愣。
            //    但**跳过自己脚下那条**：那准是旧报告（那格以前有敌人，现在自己站在上面）。
            Contact pick = default(Contact);
            bool found = false;
            for (int i = 0; i < unit.Contacts.Count; i++)
            {
                var c = unit.Contacts[i];
                if (c.X == unit.X && c.Y == unit.Y) continue;
                if (found && c.ReportedAt <= pick.ReportedAt) continue;
                pick = c;
                found = true;
            }
            if (found)
            {
                gx = pick.X;
                gy = pick.Y;
                return;
            }

            // ③ 一无所获 → 夺砦。四个人分成两路，别挤在一条道上。
            FortOf(unit.Side.Other(), out gx, out gy);
            int lane = (unit.NumberId % 3) - 1;
            gy = Math.Max(0, Math.Min(Map.Height - 1, gy + lane));
        }

        // ------------------------------------------------------------------
        // 胜负
        // ------------------------------------------------------------------

        private void CheckOutcome()
        {
            if (Result != Outcome.Undecided) return;

            int p = AliveCount(Side.Player);
            int e = AliveCount(Side.Enemy);

            if (p == 0 || e == 0)
            {
                EndTick = Tick;
                if (p == 0 && e == 0)
                {
                    Result = Outcome.Stalemate;
                    ResultLine = "两军俱灭";
                }
                else if (e == 0)
                {
                    Result = Outcome.PlayerWins;
                    ResultLine = "东军尽没";
                }
                else
                {
                    Result = Outcome.EnemyWins;
                    ResultLine = "西军尽没";
                }
                return;
            }

            // 断补给：活着却占不回自己的砦，连撑 Rules.BreakTicks 个 tick 就崩。
            for (int i = 0; i < _sideOrder.Length; i++)
            {
                Side s = _sideOrder[i];
                bool starving = true;
                foreach (var u in LiveUnitsOf(s))
                {
                    if (OnOwnFort(u)) { starving = false; break; }
                }
                if (!starving) { _brokenSince[i] = -1; continue; }

                if (_brokenSince[i] < 0) _brokenSince[i] = Tick;
                if (Tick - _brokenSince[i] < Rules.BreakTicks) continue;

                EndTick = Tick;
                if (s == Side.Player)
                {
                    Result = Outcome.EnemyWins;
                    ResultLine = "西军补给断绝 " + Rules.BreakTicks + " 刻，全线崩溃";
                }
                else
                {
                    Result = Outcome.PlayerWins;
                    ResultLine = "东军补给断绝 " + Rules.BreakTicks + " 刻，全线崩溃";
                }
                return;
            }

            if (Tick >= Rules.MaxTicks)
            {
                EndTick = Tick;
                Result = Outcome.Stalemate;
                ResultLine = "战线僵持 " + Rules.MaxTicks + " 刻，各自收兵";
            }
        }

        // ------------------------------------------------------------------
        // 战后复盘 —— 直接折叠 append-only 世界史，不另存一份录像
        // ------------------------------------------------------------------

        public IReadOnlyList<WorldFact> History => _world.History;

        public SimWorld World => _world;

        /// <summary>诊断：把「真相」和「双方的信念」并排打出来，找感知 bug 时用。</summary>
        public string Trace()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("      真相  ");
            foreach (var u in LiveUnits())
                sb.Append(u.Name).Append('@').Append(u.X).Append(',').Append(u.Y).Append(' ');
            sb.AppendLine();

            foreach (Side side in new[] { Side.Player, Side.Enemy })
            {
                sb.Append("      ").Append(side.Name()).Append("信念 ");
                bool any = false;
                foreach (var u in AllUnits)
                {
                    if (u.Side != side || !u.Alive || u.Contacts.Count == 0) continue;
                    any = true;
                    sb.Append(u.Name).Append('[');
                    for (int i = 0; i < u.Contacts.Count; i++)
                    {
                        var c = u.Contacts[i];
                        if (i > 0) sb.Append(' ');
                        sb.Append(c.X).Append(',').Append(c.Y).Append('@').Append(c.ReportedAt).Append("(+").Append(c.Age(Tick)).Append(')');
                    }
                    sb.Append("] ");
                }
                if (!any) sb.Append("（无）");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        /// <summary>
        /// 某个 tick 结算出来的动作事实（按写入序，已是稳定序）。
        /// 滤掉「整备」「补给」这类每刻都有的噪音 —— 只留真正改变了战局的那些。
        /// </summary>
        public List<string> VerdictsAt(int tick)
        {
            var list = new List<string>();
            foreach (var f in _world.History)
            {
                if (f.At != tick) continue;
                var a = f as ActionResolvedFact;
                if (a == null || string.IsNullOrEmpty(a.Reason)) continue;
                if (a.Reason.StartsWith("整备", StringComparison.Ordinal)) continue;
                if (a.Reason.StartsWith("补给", StringComparison.Ordinal)) continue;
                if (a.Reason == "无变化" || a.Reason == "已溃散") continue;
                if (a.Reason.EndsWith("已不存在", StringComparison.Ordinal)) continue;
                var actor = FindUnit(a.From);
                list.Add((actor != null ? actor.Name + "·" + actor.Kind.Full() : "界河") + " " + a.Reason);
            }
            return list;
        }
    }
}
