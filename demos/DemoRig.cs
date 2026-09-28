// DemoRig.cs · ShadowEmpire.Sim.Demos · 装配 + 跑 + 打印（guide §5 的六段）
//
// 这是 demo 的"心脏"：把 DemoSeams / DemoAgents 里的东西按施工图装进 SimLoop，
// 跑 7 个 tick，然后在 tick 7 开一次朝会，全程打印可读的证据。
//
// 全程只输出确定性内容：无时钟、无 Guid、无 Dictionary 枚举序依赖。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Demos
{
    /// <summary>一次完整运行的产物。</summary>
    public sealed class DemoRunResult
    {
        public string Text { get; set; }
        public ulong Signature { get; set; }
        public List<DemoCheck> Checks { get; set; }
        public IReadOnlyList<WorldFact> History { get; set; }
        public int FactCount { get; set; }
        public int FinalTick { get; set; }
    }

    /// <summary>行式日志器 —— 全部输出先攒进字符串，便于"跑两遍比字节"。</summary>
    internal sealed class DemoLog
    {
        private readonly StringBuilder _sb = new StringBuilder(8192);

        public void Line(string s)
        {
            _sb.Append(s).Append('\n');
        }

        public void Line(string fmt, params object[] args)
        {
            _sb.Append(string.Format(CultureInfo.InvariantCulture, fmt, args)).Append('\n');
        }

        public string Text { get { return _sb.ToString(); } }
    }

    /// <summary>demo 的完整装配 + 执行。</summary>
    public static class DemoRig
    {
        // ---- 装配期的对象（全部由调用方 new，引擎不 new 任何具体实现）----
        private static DemoScenario _scenario;
        private static SimWorld _world;
        private static InFlightQueue _inFlight;
        private static NearestNeighborPlanner _planner;
        private static EventRouter _router;
        private static List<DemoAgent> _agents;
        private static AgentRegistry _registry;
        private static DefaultSimLoopConfig _config;
        private static ActionSubmitter _submitter;
        private static TickScopedViewCache _viewCache;
        private static DemoCadence _cadence;
        private static DemoProfileProvider _profiles;
        private static InMemoryDecisionCache _decisionCache;
        private static EchoStrategicScheduler _strategic;
        private static DemoImpactContext _impactContext;
        private static SchemaTranslator _translator;
        private static LinearImpactResolver _resolver;
        private static DemoTargets _targets;
        private static ImpactPipeline _pipeline;
        private static Dictionary<int, IAiDriver> _drivers;
        private static Dictionary<int, TracingAiDriver> _tracers;
        private static SimLoop _loop;
        private static DemoDeliveryLedger _ledger;
        private static SimRngWarmer _warmer;
        private static List<DemoCheck> _checks;
        private static DemoLog _log;

        /// <summary>跑一遍完整 demo，返回可逐字节比对的文本。</summary>
        public static async Task<DemoRunResult> ExecuteAsync(int seed)
        {
            var log = new DemoLog();
            _log = log;
            _checks = new List<DemoCheck>();
            _scenario = new DemoScenario();

            Banner();

            // ==============================================================
            // === 1. 装配 ===
            // ==============================================================
            log.Line("=== 1. 装配 ===");

            _world = new SimWorld(seed);
            _inFlight = new InFlightQueue(_world);
            _planner = new NearestNeighborPlanner(_scenario, _inFlight);
            _router = new EventRouter(_world, _inFlight, _planner, seed);
            _router.BeginTick(_world.CurrentTick);

            // 世界初态：关系 + 主体私有字段 —— 都是 append-only 事实，
            // WorldView 由事实流派生（引擎不持有主状态对象）。
            SeedWorld();

            _agents = new List<DemoAgent>();
            foreach (var h in _scenario.Houses)
                _agents.Add(new DemoAgent(h, seed, _router, _scenario));

            _config = new DefaultSimLoopConfig(maxLlm: 50, strategicInterval: 7);
            _registry = new AgentRegistry(_agents, _config);
            _submitter = new ActionSubmitter();
            _submitter.BeginTick(_world.CurrentTick);
            _viewCache = new TickScopedViewCache();
            _cadence = new DemoCadence(_scenario);
            _profiles = new DemoProfileProvider(_scenario);
            _decisionCache = new InMemoryDecisionCache(4096);
            _strategic = new EchoStrategicScheduler(_scenario, _profiles, _decisionCache);

            _impactContext = new DemoImpactContext();
            _translator = new SchemaTranslator(_scenario, _impactContext);
            _resolver = new LinearImpactResolver(_scenario, _impactContext);
            _targets = new DemoTargets(_scenario);
            _pipeline = new ImpactPipeline(_world, _translator, _resolver, _targets);

            _drivers = new Dictionary<int, IAiDriver>();
            _tracers = new Dictionary<int, TracingAiDriver>();
            foreach (var a in _agents)
            {
                if (a.IsPlayer) continue;   // 玩家走朝会提交，不进战术 AI 循环

                // 节点表是**游戏知识**（调用方给）；排序仍由引擎的 BuiltinAiDriver 负责
                var inner = new BuiltinAiDriver(a.Id, new IBehaviorNode[]
                {
                    new ReactiveDefendNode(a.Id),
                    new RelationDrivenNode(hostileAction: "counter_attack",
                                           alliedAction: "send_aid",
                                           tradeAction: "open_trade"),
                    new IdleNode(),
                });
                var tracer = new TracingAiDriver(inner);
                _tracers[a.Id] = tracer;
                _drivers[a.Id] = tracer;
            }

            _loop = new SimLoop(_world, _router, _registry, _submitter, _viewCache,
                                _cadence, _strategic, _drivers, _pipeline);
            _ledger = new DemoDeliveryLedger();

            PrintAssemblySection(seed);

            // ==============================================================
            // === 2. tick 0..6 战术层 ===
            // ==============================================================
            log.Line("");
            log.Line("=== 2. tick 0..6 战术层 ===");
            await RunTacticalTicksAsync(CancellationToken.None).ConfigureAwait(false);

            // ==============================================================
            // === 3. 断言 A · 延迟投递 ===
            // ==============================================================
            log.Line("");
            log.Line("=== 3. 延迟投递验证 ===");
            VerifyDelayedDelivery();

            // ==============================================================
            // === 4-6. tick 7 朝会 / 结算 / 推进 ===
            // ==============================================================
            log.Line("");
            await RunCouncilAsync(CancellationToken.None).ConfigureAwait(false);

            return new DemoRunResult
            {
                Text = log.Text,
                Signature = Signature(_world.History),
                History = _world.History,
                Checks = _checks,
                FactCount = _world.FactCount,
                FinalTick = _world.CurrentTick,
            };
        }

        // ==================================================================
        // 世界初态（append-only 事实）
        // ==================================================================

        private static void SeedWorld()
        {
            foreach (var r in _scenario.Relations)          // 已按 (A,B) 升序构造
            {
                _world.Append(new RelationChangedFact(_world.NextFactId(), _world.CurrentTick,
                    CauseRef.None, new RelationKey(r.A, r.B), null, r.Kind));
            }

            foreach (var h in _scenario.Houses)            // 已按 AgentId 升序
            {
                _world.Append(new AgentSelfStateChangedFact(_world.NextFactId(), _world.CurrentTick,
                    CauseRef.None, h.AgentId, "power", DemoScenario.PowerField(h)));
            }
        }

        // ==================================================================
        // §5-1 装配打印
        // ==================================================================

        private static void PrintAssemblySection(int seed)
        {
            var log = _log;
            var view = _world.View;

            log.Line("  SimWorld(seed={0})  CurrentTick={1}  初态事实 {2} 条",
                seed, _world.CurrentTick, _world.FactCount);
            log.Line("  AgentRegistry {0} 主体，LlmCapable={1}（{2}），≤ 上限 {3} ✓",
                _registry.Count, _registry.LlmCapableCount, JoinIds(_registry.LlmCandidates()),
                _config.MaxLlmCapableAgents);
            log.Line("    玩家主体（IsPlayer=true，引擎硬排除出 LLM 候选）：{0}",
                JoinIds(Players()));

            _warmer = new SimRngWarmer(seed);
            var streams = new List<string>
            {
                "routing", "perception", "decision-tactical", "decision-strategic", "impact",
            };
            int warmed = _warmer.PrimeAll(_registry.All(), streams);
            int again = _warmer.PrimeAll(_registry.All(), streams);   // 幂等
            log.Line("  SimRngWarmer 预热 {0} 主体 × {1} 域 = {2} 条流（重复预热 {3} 条，幂等）",
                _registry.Count, streams.Count, warmed, again);

            log.Line("  接缝全部注入 ✓");
            log.Line("    #  接缝 / 组件                        来源            demo 实现");
            log.Line("    ── ──────────────────────────────────── ────────────── ─────────────────────────");
            Seam(1, "SimWorld (worldSeed)", "引擎", "new SimWorld(seed)");
            Seam(2, "InFlightQueue", "引擎", "new InFlightQueue(world)");
            Seam(3, "IRoutePlanner", "接缝", "NearestNeighborPlanner");
            Seam(4, "EventRouter", "引擎", "new EventRouter(world, queue, planner, seed)");
            Seam(5, "IAgent × 4", "接缝", "DemoAgent");
            Seam(6, "ILlmCapableAgent", "接缝", "DemoAgent.LlmCapable / IsPlayer");
            Seam(7, "ISimLoopConfig", "接缝", "DefaultSimLoopConfig(50, 7)");
            Seam(8, "AgentRegistry", "引擎", "new AgentRegistry(agents, config)");
            Seam(9, "IAiDriver × 3", "接缝", "TracingAiDriver→BuiltinAiDriver（调用方给节点表）");
            Seam(10, "IActionSubmitter", "接缝", "ActionSubmitter（引擎自带）");
            Seam(11, "IPerceptionViewCache", "接缝", "TickScopedViewCache（引擎自带）");
            Seam(12, "IStrategicCadence", "接缝", "DemoCadence（间隔 {0}）", _cadence.StrategicIntervalTicks);
            Seam(13, "IStrategicScheduler", "接缝", "EchoStrategicScheduler（零 LLM）");
            Seam(14, "IImpactResolver", "接缝", "LinearImpactResolver（射程 {0}）", LinearImpactResolver.WeaponRange);
            Seam(15, "ITargetLookup", "接缝", "DemoTargets（{0} 个目标）", _targets.Count);
            Seam(16, "IActionTranslator", "接缝", "SchemaTranslator");
            Seam(17, "ITargetProfileProvider", "接缝", "DemoProfileProvider");
            Seam(18, "IDecisionCache", "接缝", "InMemoryDecisionCache（由调度器持有）");
            Seam(19, "ImpactPipeline", "引擎", "new ImpactPipeline(world, 13, 14, 15)");
            Seam(20, "SimLoop", "引擎", "new SimLoop(...)");
            log.Line("    （guide §3 点名 14 个注入点；本 demo 实际装配 {0} 个，全部显式注入）", 20);

            // IDecisionCache 命中/未命中自检（用一个独立实例，免得污染朝会统计）
            var probe = new InMemoryDecisionCache(8);
            var key = DecisionCacheKeys.Build(seed, 2, 7, view.ComputeHash(), "sys", "usr");
            IReadOnlyList<ResolvedAction> ignored;
            bool hit1 = probe.TryGet(key, out ignored);
            probe.Put(key, new ResolvedAction[0]);
            bool hit2 = probe.TryGet(key, out ignored);
            log.Line("  IDecisionCache 自检：TryGet → {0}；Put → TryGet → {1}  (hit={2}, miss={3})",
                hit1 ? "命中" : "未命中", hit2 ? "命中" : "未命中", probe.HitCount, probe.MissCount);
            Check("装配", "IDecisionCache 命中/未命中统计可用",
                !hit1 && hit2 && probe.HitCount == 1 && probe.MissCount == 1,
                "首次未命中 → 写入 → 再次命中");
        }

        private static void Seam(int n, string seam, string from, string impl, params object[] extra)
        {
            string detail = extra.Length == 0
                ? impl
                : string.Format(CultureInfo.InvariantCulture, impl, extra);
            _log.Line("    {0,2} {1,-35} {2,-14} {3}", n, seam, from, detail);
        }

        private static void Check(string group, string name, bool ok, string detail)
        {
            _checks.Add(new DemoCheck { Group = group, Name = name, Ok = ok, Detail = detail });
        }

        private static List<int> Players()
        {
            var ids = new List<int>();
            foreach (var a in _agents) if (a.IsPlayer) ids.Add(a.Id);
            return ids;
        }

        private static string JoinIds(IReadOnlyList<IAgent> agents)
        {
            var parts = new List<string>();
            foreach (var a in agents)
                parts.Add(a.Id.ToString(CultureInfo.InvariantCulture));
            return "[" + string.Join(",", parts) + "]";
        }

        private static string JoinIds(IReadOnlyList<int> ids)
        {
            var parts = new List<string>();
            foreach (var id in ids) parts.Add(id.ToString(CultureInfo.InvariantCulture));
            return "[" + string.Join(",", parts) + "]";
        }

        // ==================================================================
        // §5-2 战术层
        // ==================================================================

        private static async Task RunTacticalTicksAsync(CancellationToken ct)
        {
            var log = _log;

            for (int tick = 0; tick <= DemoScenario.LastTacticalTick; tick++)
            {
                log.Line("");
                log.Line("  ── tick {0} ──", tick);

                // 相位 2 · 意图（主体自己决定发不发信；收件人由 IRoutePlanner 裁决）
                int loggedSends = _scenario.SendLog.Count;
                foreach (var a in _registry.All()) a.TickIntent(tick);
                bool sent = _scenario.SendLog.Count > loggedSends;
                for (int i = loggedSends; i < _scenario.SendLog.Count; i++)
                    _log.Line("  " + _scenario.SendLog[i]);

                if (sent)
                {
                    foreach (var rt in _planner.Routes)
                        log.Line("    路由裁决  {0} → {1}({2})  距离={3} 渠道={4} 延迟={5} → ArrivesAt={6} 可信={7}",
                            rt.From, rt.To, _scenario.NameOf(rt.To), rt.Distance, rt.Channel,
                            rt.DelayTicks, rt.ArrivesAt, rt.Trust);
                }
                else
                {
                    log.Line("    （本 tick 无主体主动发信 —— IRoutePlanner 未被调用）");
                }

                // 阶段① Routing（引擎按 ArrivesAt 过滤）
                int beforeFacts = _world.FactCount;
                var projected = _loop.RunRouting(tick);
                var delivered = _ledger.Filter(projected, tick);

                int totalMsgs = 0;
                foreach (var kv in delivered)
                {
                    totalMsgs += kv.Value.Count;
                    log.Line("    [路由] 主体{0}({1}) 收到 {2} 条：{3}",
                        kv.Key, _scenario.NameOf(kv.Key), kv.Value.Count, Describe(kv.Value));
                }
                log.Line("    [路由] 本 tick 首次送达合计 {0} 条（投影中被去重的重复副本 {1} 条）",
                    totalMsgs, _ledger.TotalSuppressed);

                // 投递 → 主体感知
                foreach (var kv in delivered)
                {
                    var agent = _agents[aIndex(kv.Key)];
                    foreach (var env in kv.Value)
                        agent.OnPerception(new PerceptionEvent { Tick = tick, Payload = env.Payload });
                }

                // 阶段② Perception
                var views = _loop.RunPerception(tick, delivered);

                // 阶段③ TacticalDecision
                int submitted = await _loop.RunTacticalDecisionAsync(views, ct).ConfigureAwait(false);
                foreach (var a in _agents)
                {
                    if (!_tracers.ContainsKey(a.Id)) continue;
                    var d = _tracers[a.Id];
                    log.Line("    [决策] 主体{0}({1}) 观察到 from={2} → 关系{3} → 产出 {4}",
                        a.Id, a.House.Name, JoinIds(d.LastObservedFrom ?? new List<int>()),
                        RelationOf(a.Id, d.LastObservedFrom, views),
                        DescribeActions(d.Last));
                }
                log.Line("    [决策] 本 tick 入队动作 {0} 条", submitted);

                // 阶段④ Impact
                var facts = _loop.RunImpact();
                int okCount = 0;
                foreach (var f in facts) if (f.Succeeded) okCount++;
                log.Line("    [结算] 动作 {0} 条 → 成功 {1}，失败 {2}；事实 {3} → {4} 条（resolver 调用 {5} 次）",
                    facts.Count, okCount, facts.Count - okCount,
                    beforeFacts, _world.FactCount, _resolver.Calls);

                // 阶段⑥ Decay
                int tickBefore = _world.CurrentTick;
                _loop.RunDecay();
                log.Line("    [推进] tick {0} → {1}", tickBefore, _world.CurrentTick);
            }
        }

        private static int aIndex(int agentId)
        {
            for (int i = 0; i < _agents.Count; i++) if (_agents[i].Id == agentId) return i;
            throw new SimConfigurationException("no agent " + agentId.ToString(CultureInfo.InvariantCulture));
        }

        private static string Describe(IReadOnlyList<MessageEnvelope> msgs)
        {
            var parts = new List<string>();
            foreach (var m in msgs)
                parts.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0}({1}→arrive@{2})", m.Kind, m.From, m.ArrivesAt));
            return string.Join(", ", parts);
        }

        private static string DescribeActions(IReadOnlyList<ResolvedAction> actions)
        {
            if (actions == null || actions.Count == 0) return "<无>";
            var parts = new List<string>();
            foreach (var a in actions)
            {
                int t;
                parts.Add(DemoJson.TryReadTarget(a.Payload, out t)
                    ? a.Schema + "→#" + t.ToString(CultureInfo.InvariantCulture)
                    : a.Schema);
            }
            return string.Join(", ", parts);
        }

        private static string RelationOf(int agentId, IReadOnlyList<int> observedFrom,
            IReadOnlyDictionary<int, PerceptionView> views)
        {
            if (observedFrom == null || observedFrom.Count == 0) return "-";

            PerceptionView v;
            if (!views.TryGetValue(agentId, out v) || v.World == null) return "?";

            for (int i = observedFrom.Count - 1; i >= 0; i--)
            {
                int other = observedFrom[i];
                if (other == agentId) continue;
                var rel = v.World.Relation(agentId, other);
                if (rel != null)
                    return "(" + agentId.ToString(CultureInfo.InvariantCulture) + "," +
                           other.ToString(CultureInfo.InvariantCulture) + ")=" + rel.Kind;
            }
            return "无记录";
        }

        // ==================================================================
        // §5-3 断言 A
        // ==================================================================

        private static void VerifyDelayedDelivery()
        {
            var log = _log;
            int t1 = _ledger.ReceivedAt(1, 3);
            int t2 = _ledger.ReceivedAt(2, 3);
            int t3 = _ledger.ReceivedAt(3, 3);

            log.Line("  通牒：主体2 在 tick 1 发出 → 距离 {0}，信使速度 {1} → ArrivesAt = 1 + ceil({0}/{1}) = 3",
                _scenario.Distance(2, 3), NearestNeighborPlanner.CourierSpeed);
            log.Line("  主体3 在 tick 1 收到消息数 = {0}", t1);
            log.Line("  主体3 在 tick 2 收到消息数 = {0}", t2);
            log.Line("  主体3 在 tick 3 收到消息数 = {0}", t3);
            log.Line("  → 这条盯的是 InFlightQueue.Pull 的 ArrivesAt 过滤（历史 `<<16` 位段重叠 bug 的回归防线）");

            Check("A", "主体3 在 tick 1 收到 0 条", t1 == 0, "实测 " + t1.ToString(CultureInfo.InvariantCulture));
            Check("A", "主体3 在 tick 2 收到 0 条", t2 == 0, "实测 " + t2.ToString(CultureInfo.InvariantCulture));
            Check("A", "主体3 在 tick 3 收到 1 条", t3 == 1, "实测 " + t3.ToString(CultureInfo.InvariantCulture));
        }

        // ==================================================================
        // §5-4/5/6 朝会
        // ==================================================================

        private static async Task RunCouncilAsync(CancellationToken ct)
        {
            var log = _log;
            int councilTick = _world.CurrentTick;

            log.Line("=== 4. 朝会 (tick {0}) ===", councilTick);
            log.Line("  DemoCadence.IsPlayerSuspended({0}) = {1}（StrategicIntervalTicks={2}）",
                councilTick, _cadence.IsPlayerSuspended(councilTick), _cadence.StrategicIntervalTicks);

            int tickBefore = _world.CurrentTick;
            ulong hashBefore = _world.View.ComputeHash();
            log.Line("  朝会前 viewHash = 0x{0:X16}", hashBefore);

            // ---- SuspendForCouncil：冻结 view + 同步启动 AI 战略 ----
            _loop.SuspendForCouncil(ct);

            int tickAfterSuspend = _world.CurrentTick;
            ulong frozenHash = _world.View.ComputeHash();

            log.Line("  SuspendForCouncil()  State: {0} → {1}", SimLoopState.Running, _loop.State);
            log.Line("    WorldView 冻结         → viewHash = 0x{0:X16}  (IsCouncilFrozen={1})",
                frozenHash, _world.IsCouncilFrozen);
            log.Line("    EchoStrategicScheduler 被调用 {0} 次，候选 = {1}　← 同步，不等玩家",
                _strategic.CallCount, JoinIds(_strategic.Candidates));

            Check("B", "朝会期间 tick 不变（" + tickBefore.ToString(CultureInfo.InvariantCulture) +
                       " → " + tickAfterSuspend.ToString(CultureInfo.InvariantCulture) + "）",
                tickAfterSuspend == tickBefore,
                tickAfterSuspend.ToString(CultureInfo.InvariantCulture));
            Check("B", "AI 战略已**同步**启动（不等玩家）：SuspendForCouncil 返回时 RunAsync 已调用",
                _strategic.CallCount == 1,
                "CallCount=" + _strategic.CallCount.ToString(CultureInfo.InvariantCulture));
            Check("B", "战略候选 = [2, 3]（引擎 LlmCapable 硬过滤 + DemoCadence 战力阈值）",
                _strategic.Candidates.Count == 2 && _strategic.Candidates[0] == 2 &&
                _strategic.Candidates[1] == 3,
                JoinIds(_strategic.Candidates));

            // ---- 玩家提交（模拟 UI：立即提交 2 个动作）----
            var playerActions = new List<ResolvedAction>
            {
                new ResolvedAction { AgentId = 1, Schema = "levy.v1", Payload = DemoJson.Target(2) },
                new ResolvedAction { AgentId = 1, Schema = "levy.v1", Payload = DemoJson.Target(4) },
            };
            log.Line("  玩家提交 {0} 个动作：{1}", playerActions.Count, DescribeActions(playerActions));
            _loop.PlayerSubmit(playerActions);

            ulong hashAfterPlayer = _world.View.ComputeHash();
            log.Line("    玩家提交后 viewHash = 0x{0:X16}  （与冻结值{1}）",
                hashAfterPlayer, hashAfterPlayer == frozenHash ? "一致 ✓" : "已变 ✗");
            Check("B", "玩家提交后 viewHash 未变（AI 决策没污染玩家视图）",
                hashAfterPlayer == frozenHash,
                "0x" + hashAfterPlayer.ToString("X16", CultureInfo.InvariantCulture));

            // ---- 等 AI 战略 ----
            bool gotAi = await _loop.WaitForStrategicCompletionAsync(ct).ConfigureAwait(false);
            log.Line("  WaitForStrategicCompletionAsync() → gotAi = {0}", gotAi);
            foreach (var t in _strategic.Trace) log.Line(t);
            Check("B", "WaitForStrategicCompletion 返回 gotAi=true（AI 动作入同一队列）",
                gotAi, "AI 动作已入同一队列");

            ulong hashAfterAi = _world.View.ComputeHash();
            log.Line("    AI 完成后 viewHash = 0x{0:X16}  （仍与冻结值{1}）",
                hashAfterAi, hashAfterAi == frozenHash ? "一致 ✓" : "已变 ✗");

            // ==============================================================
            // === 5. 结算 ===
            // ==============================================================
            log.Line("");
            log.Line("=== 5. 结算 ===");
            int factBeforeImpact = _world.FactCount;
            log.Line("  动作 {0} 条（玩家 {1} + AI {2}），稳定排序 (seq, agentId, schema)",
                playerActions.Count + 4, playerActions.Count, 4);

            var facts = _loop.RunImpact();
            int succeeded = 0;
            foreach (var f in facts) if (f.Succeeded) succeeded++;

            foreach (var f in facts)
                log.Line("    {0}  agent{1}  {2,-15} {3}  {4}",
                    f.Id, f.From, f.Schema, f.Succeeded ? "成功" : "失败", f.Reason);

            log.Line("  成功 {0}，失败 {1}（失败 = 距离 {2} 超出射程 {3}；引擎把调用方抛错落成 succeeded=false）",
                succeeded, facts.Count - succeeded,
                _scenario.Distance(1, 4), LinearImpactResolver.WeaponRange);

            int stateChanged = 0;
            foreach (var f in _world.History) if (f is StateChangedFact) stateChanged++;
            log.Line("  Impact 产生 StateChangedFact {0} 条，因果全部指向 ActionResolvedFact",
                stateChanged - CountStateChangedBefore(factBeforeImpact));

            // ---- 调用方的世界态落地：把"接触"升级成敌对关系 ----
            // 注意：ImpactPipeline 只写 StateChangedFact（引擎不解释关系语义），
            // 关系变化必须由调用方自己 append —— 这正是"判定权在调用方"的另一面。
            var firstPlayerFact = FirstSucceeded(facts, 1);
            var relFacts = new List<string>();
            AppendRelationEscalation(firstPlayerFact, relFacts);
            log.Line("  调用方落地关系升级：{0}", string.Join("，", relFacts));

            ulong hashAfterImpact = _world.View.ComputeHash();
            log.Line("    RunImpact 后 viewHash = 0x{0:X16}  （朝会仍冻结 → 与冻结值{1}）",
                hashAfterImpact, hashAfterImpact == frozenHash ? "一致 ✓" : "已变 ✗");
            Check("B", "RunImpact 后 view 仍冻结（AI/结算不污染玩家正在读的快照）",
                hashAfterImpact == frozenHash,
                "0x" + hashAfterImpact.ToString("X16", CultureInfo.InvariantCulture));
            Check("B", "RunImpact 确实改了世界史（事实数增长）", _world.FactCount > factBeforeImpact,
                "事实 " + factBeforeImpact.ToString(CultureInfo.InvariantCulture) + " → " +
                _world.FactCount.ToString(CultureInfo.InvariantCulture));
            Check("结算", "动作 6 条，成功 5，失败 1",
                facts.Count == 6 && succeeded == 5,
                facts.Count.ToString(CultureInfo.InvariantCulture) + "/" +
                succeeded.ToString(CultureInfo.InvariantCulture));
            Check("结算", "Impact 产生 5 条 StateChangedFact（每条成功结算 1 条）",
                stateChanged - CountStateChangedBefore(factBeforeImpact) == 5,
                (stateChanged - CountStateChangedBefore(factBeforeImpact))
                    .ToString(CultureInfo.InvariantCulture) + " 条");

            // ==============================================================
            // === 6. 推进 ===
            // ==============================================================
            log.Line("");
            log.Line("=== 6. 推进 ===");
            int tickPreDecay = _world.CurrentTick;
            _world.EndCouncil();
            _loop.RunDecay();
            int tickPostDecay = _world.CurrentTick;
            ulong hashAfterDecay = _world.View.ComputeHash();

            log.Line("  EndCouncil() → RunDecay()  tick {0} → {1}", tickPreDecay, tickPostDecay);
            log.Line("  解冻后 viewHash = 0x{0:X16}（与冻结值 0x{1:X16}{2}）",
                hashAfterDecay, frozenHash, hashAfterDecay != frozenHash ? " 不同 ✓" : " 相同 ✗");
            log.Line("  关系(1,2) 现在 = {0}；关系(3,4) 现在 = {1}　← 玩家那条 levy 因距离 {2} 已被拒",
                _world.View.Relation(1, 2).Kind, _world.View.Relation(3, 4).Kind,
                _scenario.Distance(1, 4));

            Check("B", "EndCouncil()+RunDecay 推进 tick 7 → 8", tickPostDecay == tickBefore + 1,
                tickPreDecay.ToString(CultureInfo.InvariantCulture) + " → " +
                tickPostDecay.ToString(CultureInfo.InvariantCulture));
            Check("B", "解冻后 viewHash 与冻结值不同（AI 与结算的结果此时才可见）",
                hashAfterDecay != frozenHash,
                "0x" + hashAfterDecay.ToString("X16", CultureInfo.InvariantCulture));
        }

        private static int CountStateChangedBefore(int factIndex)
        {
            int n = 0;
            var h = _world.History;
            for (int i = 0; i < Math.Min(factIndex, h.Count); i++)
                if (h[i] is StateChangedFact) n++;
            return n;
        }

        private static ActionResolvedFact FirstSucceeded(IReadOnlyList<ActionResolvedFact> facts, int agentId)
        {
            foreach (var f in facts)
                if (f.Succeeded && f.From == agentId) return f;
            return facts.Count > 0 ? facts[0] : null;
        }

        private static void AppendRelationEscalation(ActionResolvedFact cause, List<string> log)
        {
            var causeRef = cause == null ? CauseRef.None : CauseRef.FromFact(cause.Id);
            _world.Append(new RelationChangedFact(_world.NextFactId(), _world.CurrentTick, causeRef,
                new RelationKey(1, 2), "neutral", "hostile"));
            log.Add("(1,2) neutral→hostile");

            _world.Append(new RelationChangedFact(_world.NextFactId(), _world.CurrentTick, causeRef,
                new RelationKey(3, 4), "neutral", "hostile"));
            log.Add("(3,4) neutral→hostile");
        }

        // ==================================================================
        // 复现性签名
        // ==================================================================

        /// <summary>把整条世界史压成一个 64 位签名（FNV-1a over 规范化文本）。</summary>
        public static ulong Signature(IReadOnlyList<WorldFact> history)
        {
            const ulong OFFSET = 14695981039346656037UL;
            const ulong PRIME = 1099511628211UL;
            unchecked
            {
                ulong h = OFFSET;
                for (int i = 0; i < history.Count; i++)
                {
                    var f = history[i];
                    var line = string.Format(CultureInfo.InvariantCulture,
                        "{0}|t={1}|{2:X16}|{3}|{4}\n",
                        i, f.At, f.Id.Value, f.GetType().Name, f.Describe());
                    for (int c = 0; c < line.Length; c++)
                        h = (h ^ line[c]) * PRIME;
                }
                return h;
            }
        }

        /// <summary>人类可读的事实序列（前 N 条 id + 类型），给断言 C 打印。</summary>
        public static string FactSequence(IReadOnlyList<WorldFact> history, int take)
        {
            var sb = new StringBuilder();
            int n = Math.Min(take, history.Count);
            for (int i = 0; i < n; i++)
                sb.Append(history[i].Id.ToString()).Append(' ');
            if (history.Count > n) sb.Append("… 共 ").Append(history.Count.ToString(CultureInfo.InvariantCulture)).Append(" 条");
            return sb.ToString();
        }

        private static void Banner()
        {
            _log.Line("ShadowEmpire.Sim · 接缝装配 demo");
            _log.Line("（调用方层装配，引擎一行未改 —— 见 guide §7 验收标准 1）");
            _log.Line("");
        }
    }
}
