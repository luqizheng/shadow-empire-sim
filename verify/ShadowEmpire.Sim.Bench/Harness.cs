// Harness.cs · SimBench · 栈二装配与 tick 驱动
//
// 装配形状：docs/engine/seams.md §4.1「最小装配示例（栈二 · SimWorld 系）」
// 活体参考：verify/ShadowEmpire.WarCore/Battle.cs:116-138
//
// ⚠ 只测**栈二**。栈一（WorldState / EventEngine / MessageBus）没有影响阶段，
//   什么都不调 IImpactResolver —— 测它会得到"世界史在长、世界不变"的假绿。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using ShadowEmpire.Sim;

namespace SimBench
{
    /// <summary>阶段耗时（毫秒，N 次求和）。</summary>
    internal sealed class PhaseCost
    {
        public double Routing;
        public double Observe;      // 调用方自发消息（仅 Experiment C）
        public double Perception;
        public double Tactical;
        public double Impact;
        public double Decay;
    }

    /// <summary>一次完整测量的结果。</summary>
    internal sealed class RunResult
    {
        public int Agents;
        public int Ticks;
        public int MessagesPerTick;
        public double TotalMs;
        public double MsPerTick;
        public double ActionsPerSecond;
        public long FactsPerTick;
        public long FactCount;
        public long ResolverCalls;
        public long FactsPerResolverCall;
        public long WorkingSetBytes;        // GC.GetTotalMemory(false)，跑完立刻读
        public long RetainedBytes;          // GC.GetTotalMemory(true)，强制回收后读
        public long AllocatedBytes;         // 累计分配
        public int Gen0;
        public int Gen1;
        public int Gen2;
        public double[] PerTickMs;         // 逐 tick 耗时（用于伸缩形状分析）
        public double[][] PhasePerTick;    // 逐 tick 分阶段耗时：0 routing 1 observe 2 perception 3 tactical 4 impact 5 decay
        public PhaseCost Phase;
        public int InFlightKeys;            // InFlightQueue.Count（= 副本总数）
        public int IndexKeyCount;           // (recipient,arrivesAt) 索引键数 = 红黑树节点数
        public long DeliveredCopies;        // 投递台账条数

        // --- WorldView 投影诊断（栈二「只读投影」到底有没有内容）---
        public int ViewRelationCount;      // world.View.RelationCount
        public int ViewProjectableFacts;   // 历史里 Derive 认识的那两类事实的条数
    }

    /// <summary>栈二世界的一次性装配 + 逐 tick 推进。</summary>
    internal sealed class BenchWorld
    {
        public const string MessageKind = "bench.contact";

        private readonly BenchAgent[] _agents;
        private readonly BenchDriver[] _drivers;
        private readonly BenchResolver _resolver;
        private readonly EventRouter _router;
        private readonly SimLoop _loop;
        private readonly PayloadRef _payload;
        private readonly int _messagesPerTick;
        private readonly int _agentCount;

        public SimWorld World { get; private set; }
        public InFlightQueue InFlight { get; private set; }
        public ActionSubmitter Submitter { get; private set; }
        public ImpactPipeline Impact { get; private set; }
        public AgentRegistry Registry { get; private set; }
        public BenchRouter Planner { get; private set; }
        public int AgentCount { get { return _agentCount; } }

        private BenchWorld(
            SimWorld world, InFlightQueue inFlight, EventRouter router,
            AgentRegistry registry, SimLoop loop, ActionSubmitter submitter,
            ImpactPipeline impact, BenchAgent[] agents,
            BenchDriver[] drivers, BenchResolver resolver, BenchRouter planner,
            int messagesPerTick)
        {
            World = world;
            InFlight = inFlight;
            _router = router;
            Registry = registry;
            _loop = loop;
            Submitter = submitter;
            Impact = impact;
            _agents = agents;
            _drivers = drivers;
            _resolver = resolver;
            Planner = planner;
            _messagesPerTick = messagesPerTick;
            _agentCount = agents.Length;
            _payload = new PayloadRef("bench.v1", 0L, 4);
        }

        /// <summary>
        /// 栈二最小装配。fanout = 0 → 不发消息（Experiment A/B/D 的纯动作负载）。
        /// fanout &gt; 0 → 每主体每 tick 发 messagesPerTick 条、fanout 个收件人
        /// （Experiment C/F 的消息负载）。
        /// </summary>
        public static BenchWorld Build(int agentCount, int worldSeed, int fanout, int messagesPerTick)
        {
            var units = new BenchUnit[agentCount];
            var agents = new BenchAgent[agentCount];
            var drivers = new BenchDriver[agentCount];
            var driverMap = new Dictionary<int, IAiDriver>(agentCount);
            var agentList = new List<IAgent>(agentCount);

            for (int i = 0; i < agentCount; i++)
            {
                var agent = new BenchAgent(i, worldSeed);
                var driver = new BenchDriver(agent);
                agents[i] = agent;
                units[i] = new BenchUnit(i, agent);
                drivers[i] = driver;
                agentList.Add(agent);
                driverMap.Add(i, driver);
            }

            // ---- 1. 世界（引擎实现，sealed）----
            var world = new SimWorld(worldSeed);

            // ---- 2. 投递层 ----
            var inFlight = new InFlightQueue(world);
            var planner = new BenchRouter(inFlight, worldSeed, agentCount, fanout);
            var router = new EventRouter(world, inFlight, planner, worldSeed);

            // ---- 3. 动作队列 ----
            var submitter = new ActionSubmitter();

            // ---- 4/5. 接缝 + 影响阶段（栈一没有这一段）----
            var resolver = new BenchResolver();
            var impact = new ImpactPipeline(
                world,
                new BenchTranslator(units),
                resolver,
                new BenchTargets(units));

            // ---- 6. 六阶段循环 ----
            var registry = new AgentRegistry(agentList, new DefaultSimLoopConfig());
            var loop = new SimLoop(
                world: world,
                router: router,
                registry: registry,
                submitter: submitter,
                perceptionCache: new TickScopedViewCache(),
                cadence: new BenchCadence(),
                strategic: null,
                drivers: driverMap,
                impact: impact);

            // ---- 7. 起步：两个 BeginTick 都要手动叫一次 ----
            router.BeginTick(0);
            submitter.BeginTick(0);

            return new BenchWorld(world, inFlight, router, registry, loop, submitter,
                impact, agents, drivers, resolver, planner, messagesPerTick);
        }

        /// <summary>无消息负载的快捷装配。</summary>
        public static BenchWorld Build(int agentCount, int worldSeed)
        {
            return Build(agentCount, worldSeed, 0, 0);
        }

        /// <summary>跑 <paramref name="ticks"/> 个 tick 并计时（栈二六阶段）。</summary>
        public RunResult Run(int ticks, bool recordPerTick, bool routeToAgents)
        {
            var perTick = new double[ticks];
            var phasePerTick = recordPerTick ? new double[6][] : null;
            if (recordPerTick)
                for (int p = 0; p < 6; p++) phasePerTick[p] = new double[ticks];

            var phase = new PhaseCost();
            var sw = new Stopwatch();
            var phaseSw = new Stopwatch();

            long factsAtStart = World.FactCount;
            long allocAtStart = GC.GetTotalAllocatedBytes(false);
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);

            sw.Start();
            for (int i = 0; i < ticks; i++)
            {
                double t0 = sw.Elapsed.TotalMilliseconds;

                int tick = World.CurrentTick;

                // ① 路由
                phaseSw.Restart();
                var delivered = _loop.RunRouting(tick);
                double mRouting = phaseSw.Elapsed.TotalMilliseconds;
                phase.Routing += mRouting;

                if (routeToAgents)
                {
                    // 调用方自发消息（位置同 WarCore 的 Observe 步）
                    phaseSw.Restart();
                    for (int a = 0; a < _agentCount; a++)
                    {
                        for (int m = 0; m < _messagesPerTick; m++)
                            _router.Send(a, MessageKind, _payload, TrustLevel.Medium, CauseRef.None);
                    }
                    double mObserve = phaseSw.Elapsed.TotalMilliseconds;
                    phase.Observe += mObserve;
                    if (recordPerTick) phasePerTick[1][i] = mObserve;

                    // 投递 → 主体感知（SimLoop 返回信封，调用方决定怎么用）
                    foreach (var kvp in delivered)
                    {
                        var agent = AgentAt(kvp.Key);
                        if (agent == null) continue;
                        var list = kvp.Value;
                        for (int m = 0; m < list.Count; m++)
                            agent.OnPerception(new PerceptionEvent { Tick = tick, Payload = list[m] });
                    }
                }
                if (recordPerTick) phasePerTick[0][i] = mRouting;

                // ② 感知
                phaseSw.Restart();
                var views = _loop.RunPerception(tick, delivered);
                double mPerception = phaseSw.Elapsed.TotalMilliseconds;
                phase.Perception += mPerception;

                // ③ 战术决策（每主体 1 个 ResolvedAction）
                phaseSw.Restart();
                _loop.RunTacticalDecisionAsync(views, CancellationToken.None)
                     .GetAwaiter().GetResult();
                double mTactical = phaseSw.Elapsed.TotalMilliseconds;
                phase.Tactical += mTactical;

                // ④ 影响 ← IImpactResolver 在这里被调用
                phaseSw.Restart();
                _loop.RunImpact();
                double mImpact = phaseSw.Elapsed.TotalMilliseconds;
                phase.Impact += mImpact;

                // ⑤/⑥ 战略层空转 + 衰变（推进 tick 并自动 BeginTick 下一个）
                phaseSw.Restart();
                _loop.RunDecay();
                double mDecay = phaseSw.Elapsed.TotalMilliseconds;
                phase.Decay += mDecay;

                if (recordPerTick)
                {
                    perTick[i] = sw.Elapsed.TotalMilliseconds - t0;
                    phasePerTick[2][i] = mPerception;
                    phasePerTick[3][i] = mTactical;
                    phasePerTick[4][i] = mImpact;
                    phasePerTick[5][i] = mDecay;
                }
            }
            sw.Stop();

            var result = new RunResult();
            result.Agents = _agentCount;
            result.Ticks = ticks;
            result.MessagesPerTick = _messagesPerTick;
            result.TotalMs = sw.Elapsed.TotalMilliseconds;
            result.MsPerTick = result.TotalMs / ticks;
            result.ActionsPerSecond = (double)_agentCount / (result.TotalMs / 1000.0);
            result.FactCount = World.FactCount;
            result.FactsPerTick = (World.FactCount - factsAtStart) / ticks;
            result.ResolverCalls = _resolver.Calls;
            result.FactsPerResolverCall = result.ResolverCalls == 0
                ? 0 : (World.FactCount - factsAtStart) / result.ResolverCalls;
            result.WorkingSetBytes = GC.GetTotalMemory(false);
            result.RetainedBytes = GC.GetTotalMemory(true);
            result.AllocatedBytes = GC.GetTotalAllocatedBytes(false) - allocAtStart;
            result.Gen0 = GC.CollectionCount(0) - g0;
            result.Gen1 = GC.CollectionCount(1) - g1;
            result.Gen2 = GC.CollectionCount(2) - g2;
            result.PerTickMs = recordPerTick ? perTick : null;
            result.PhasePerTick = phasePerTick;
            result.Phase = phase;
            result.InFlightKeys = InFlight.Count;
            result.IndexKeyCount = Planner.IndexKeyCount;
            result.DeliveredCopies = InFlight.DeliveredCopyCount;
            ProbeView(result);
            return result;
        }

        /// <summary>
        /// 诊断：栈二的 <c>WorldView</c> 投影到底有没有内容。
        ///
        /// <para><b>已知的引擎结构性缺口（读数来源）</b>：
        /// <c>SimWorld.Derive</c> 只投影 <c>RelationChangedFact</c> 与
        /// <c>AgentSelfStateChangedFact</c>，而栈二唯一的写入口
        /// <c>ImpactPipeline</c> 写的是 <c>StateChangedFact</c>。
        /// 全引擎没有任何一处 <c>new RelationChangedFact / new AgentSelfStateChangedFact</c>。
        /// ⇒ <c>View</c> 恒为空字典，<c>ComputeHash()</c> 只随 <c>At</c> 变。
        /// 而这次 O(history) 全量扫描正是上面那条二次漂移的来源 ——
        /// 它每 tick 扫完全部事实，产出一个**可证明恒空**的字典。</para>
        /// </summary>
        private void ProbeView(RunResult result)
        {
            result.ViewRelationCount = World.View.RelationCount;

            // 直接数一遍历史里"Derive 认识的那两类事实"各有几条
            int projectable = 0;
            var history = World.History;
            for (int i = 0; i < history.Count; i++)
            {
                if (history[i] is RelationChangedFact) projectable++;
                else if (history[i] is AgentSelfStateChangedFact) projectable++;
            }
            result.ViewProjectableFacts = projectable;
        }

        private BenchAgent AgentAt(int id)
        {
            if (id < 0 || id >= _agents.Length) return null;
            return _agents[id];
        }

        /// <summary>
        /// 量一次 <c>SimWorld.CausalChain</c> 属性读取的代价（引擎 ADR-0016 E5：
        /// 它是属性，每次读都 <c>new CausalChain(_history)</c> → O(全量历史)）。
        /// 注意：六阶段主循环**不读**它，所以它不会出现在本基准的 ms/tick 里。
        /// </summary>
        public double MeasureCausalChainRead()
        {
            var sw = Stopwatch.StartNew();
            var chain = World.CausalChain;
            sw.Stop();
            if (chain == null) throw new InvalidOperationException("CausalChain returned null");
            return sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>驱动被调次数合计（"每主体每 tick 恰好 1 个动作"的证据）。</summary>
        public long DriverCalls()
        {
            long n = 0;
            for (int i = 0; i < _drivers.Length; i++) n += _drivers[i].Calls;
            return n;
        }

        /// <summary>主体收到的投递副本总数。</summary>
        public long Perceptions()
        {
            long n = 0;
            for (int i = 0; i < _agents.Length; i++) n += _agents[i].Perceptions;
            return n;
        }

        public string DescribeWorld()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "agents={0} tick={1} facts={2} resolverCalls={3} inFlight={4} delivered={5} driverCalls={6} perceptions={7}",
                _agentCount, World.CurrentTick, World.FactCount, _resolver.Calls,
                InFlight.Count, InFlight.DeliveredCopyCount, DriverCalls(), Perceptions());
        }
    }
}
