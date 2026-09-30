// SimLoop.cs · ShadowEmpire.Sim · 编排循环与朝会状态机
//
// 设计来源：docs/engine/05-sim-loop.md §3 / §3.6 / §4
//
// 阶段顺序不可合并：Routing → Perception → TacticalDecision → Impact
//                                → [StrategicDecision] → Decay
//
// 关键不变量：
//   1. 五阶段不可合并（各阶段的理由见 05 §2.1）。
//   2. 每阶段独立稳定排序（agentId asc / (action.seq, action.id) asc）。
//   3. 决定 → 影响必须可分离：决策只收集动作，Impact 统一落地。
//   4. 朝会期间 tick **不增加**，view **冻结**（SimWorld.SnapshotForCouncil）。
//   5. 朝会启动瞬间同步发起 AI 战略调度，不等玩家决策。
//   6. PRNG 域按用途分离：routing / perception / decision-tactical
//      / decision-strategic / impact / world。

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ShadowEmpire.Sim
{
    /// <summary>Sim Loop 状态。</summary>
    public enum SimLoopState
    {
        /// <summary>正常推进。</summary>
        Running = 0,

        /// <summary>玩家朝会中 —— tick 不增加，view 冻结，AI 战略已在跑。</summary>
        Suspended = 1,

        /// <summary>玩家已提交，等 AI 战略完成。</summary>
        AwaitingAi = 2,
    }

    /// <summary>阶段枚举。</summary>
    public enum SimPhase
    {
        Routing = 0,
        Perception = 1,
        TacticalDecision = 2,
        Impact = 3,
        StrategicDecision = 4,
        Decay = 5,
    }

    /// <summary>
    /// 战略层节奏接缝(ADR-0012 D5)—— **由游戏制作者注入，引擎不写死**。
    ///
    /// <example>
    /// 回合制：StrategicIntervalTicks = ticksPerDay * 7，战略 tick 必挂起开朝会。
    /// 实时策略：StrategicIntervalTicks = 30。
    /// 回合制：  StrategicIntervalTicks = 1。
    /// </example>
    /// </summary>
    public interface IStrategicCadence
    {
        /// <summary>战略层触发的 tick 间隔。</summary>
        int StrategicIntervalTicks { get; }

        /// <summary>该 tick 是否挂起等玩家开朝会。</summary>
        bool IsPlayerSuspended(int tick);

        /// <summary>该主体本 tick 是否值得跑 LLM（触发条件由游戏制作者决定）。</summary>
        bool ShouldRunStrategic(int agentId, WorldView view);

        /// <summary>战略 tick 是否到期。</summary>
        bool IsStrategicTick(int tick)
        {
            if (StrategicIntervalTicks <= 0)
                throw new SimConfigurationException(
                    $"StrategicIntervalTicks must be positive, got {StrategicIntervalTicks}");

            return tick % StrategicIntervalTicks == 0;
        }
    }

    /// <summary>
    /// 战略调度接缝(ADR-0010 D7)—— LLM 调用的执行器。
    ///
    /// <para>
    /// 引擎不绑任何 vendor SDK。调用方实现本接口（内部用 LLamaSharp / OpenAI / ...），
    /// 返回该主体产出的动作。战术层**不经过**本接口。
    /// </para>
    /// </summary>
    public interface IStrategicScheduler
    {
        /// <summary>
        /// 为一批主体并行跑战略决策。
        /// 实现方需自己处理并发/锁（LLamaSharp 上下文非线程安全 → 引擎内串行化）。
        /// </summary>
        Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(
            IReadOnlyList<IAgent> candidates,
            SimWorld world,
            CancellationToken ct);
    }

    /// <summary>
    /// 编排循环(ADR-0012 D2)。
    /// </summary>
    public sealed class SimLoop
    {
        private readonly SimWorld _world;
        private readonly EventRouter _router;
        private readonly AgentRegistry _registry;
        private readonly ActionSubmitter _submitter;
        private readonly IPerceptionViewCache _perceptionCache;
        private readonly IStrategicCadence _cadence;
        private readonly IStrategicScheduler _strategic;      // 可为 null（无战略层游戏）
        private readonly Dictionary<int, IAiDriver> _drivers;

        private Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> _strategicTask;
        private IReadOnlyList<ResolvedAction> _playerActions;
        private SimLoopState _state = SimLoopState.Running;
        private readonly ImpactPipeline _impact;      // 可为 null（骨架记账路径）

        public SimLoop(
            SimWorld world,
            EventRouter router,
            AgentRegistry registry,
            ActionSubmitter submitter,
            IPerceptionViewCache perceptionCache,
            IStrategicCadence cadence,
            IStrategicScheduler strategic,
            Dictionary<int, IAiDriver> drivers,
            ImpactPipeline impact = null)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _router = router ?? throw new ArgumentNullException(nameof(router));
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _submitter = submitter ?? throw new ArgumentNullException(nameof(submitter));
            _perceptionCache = perceptionCache ?? throw new ArgumentNullException(nameof(perceptionCache));
            _cadence = cadence ?? throw new ArgumentNullException(nameof(cadence));
            _strategic = strategic;
            _drivers = drivers ?? new Dictionary<int, IAiDriver>();
            _impact = impact;
        }

        public SimLoopState State => _state;
        public int CurrentTick => _world.CurrentTick;

        // ------------------------------------------------------------------
        // 阶段
        // ------------------------------------------------------------------

        /// <summary>阶段 ① Routing —— 消息送达。</summary>
        public IReadOnlyDictionary<int, IReadOnlyList<MessageEnvelope>> RunRouting(int at)
        {
            var delivered = new SortedDictionary<int, IReadOnlyList<MessageEnvelope>>();
            foreach (var agent in _registry.All())      // All() 已按 id 升序
            {
                var msgs = _router.Deliver(agent.Id, at);
                if (msgs.Count > 0) delivered[agent.Id] = msgs;
            }
            return delivered;
        }

        /// <summary>
        /// 阶段 ② Perception —— 为每个主体构造 view（走缓存）。
        /// </summary>
        public IReadOnlyDictionary<int, PerceptionView> RunPerception(
            int at, IReadOnlyDictionary<int, IReadOnlyList<MessageEnvelope>> delivered)
        {
            var world = _world.View;                  // 朝会期间返回冻结快照
            var hash = world.ComputeHash();
            var views = new SortedDictionary<int, PerceptionView>();

            foreach (var agent in _registry.All())
            {
                IReadOnlyList<MessageEnvelope> msgs = null;
                if (delivered != null) delivered.TryGetValue(agent.Id, out msgs);

                var observed = ExtractSenders(msgs);
                int eventCount = observed != null ? observed.Count : 0;
                int ownerId = agent.Id;

                var view = _perceptionCache.GetOrBuild(ownerId, at, hash, () =>
                    new PerceptionView(ownerId, at, hash, eventCount, world, observed));

                views[ownerId] = view;
            }

            return views;
        }

        private static IReadOnlyList<int> ExtractSenders(IReadOnlyList<MessageEnvelope> msgs)
        {
            if (msgs == null || msgs.Count == 0) return Array.Empty<int>();

            var set = new SortedSet<int>();
            for (int i = 0; i < msgs.Count; i++) set.Add(msgs[i].From);
            return new List<int>(set);
        }

        /// <summary>
        /// 阶段 ③ TacticalDecision —— 战术层（零 LLM）。
        /// </summary>
        public async Task<int> RunTacticalDecisionAsync(
            IReadOnlyDictionary<int, PerceptionView> views, CancellationToken ct)
        {
            int submitted = 0;
            foreach (var kvp in views)              // SortedDictionary → id 升序
            {
                ct.ThrowIfCancellationRequested();
                if (!_drivers.TryGetValue(kvp.Key, out var driver)) continue;

                var actions = await driver.DecideAsync(kvp.Value, ct).ConfigureAwait(false);
                if (actions == null || actions.Count == 0) continue;

                _submitter.SubmitRange(actions);
                submitted += actions.Count;
            }
            return submitted;
        }

        /// <summary>
        /// 阶段 ④ Impact —— 统一落地（战术 + 战略 + 玩家动作一视同仁）。
        ///
        /// <para>
        /// <b>两条路径</b>：
        /// </para>
        /// <list type="number">
        ///   <item>注入了 <see cref="ImpactPipeline"/> → 走调用方接缝
        ///         （<c>IActionTranslator</c> → <c>IImpactResolver</c> → 事实流）。
        ///         这是生产路径。</item>
        ///   <item>未注入 → 每个动作标 <c>succeeded=true / reason=null</c> 直接记账。
        ///         这是**骨架路径**，仅用于无结算需求的游戏或单元测试；
        ///         生产装配应注入 pipeline（见构造函数说明）。</item>
        /// </list>
        /// </summary>
        public IReadOnlyList<ActionResolvedFact> RunImpact()
        {
            var actions = _submitter.DrainForImpact();
            if (actions.Count == 0) return Array.Empty<ActionResolvedFact>();

            // 路径①：走调用方接缝
            if (_impact != null)
                return _impact.ResolveBatch(actions).Facts;

            // 路径②：骨架记账
            // 稳定排序：(seq asc, agentId asc, schema ordinal)
            var sorted = new List<ResolvedAction>(actions);
            sorted.Sort(ImpactPipeline.CompareActions);

            var facts = new List<ActionResolvedFact>(sorted.Count);
            foreach (var a in sorted)
            {
                var factId = _world.NextFactId();
                var fact = new ActionResolvedFact(factId, _world.CurrentTick,
                    CauseRef.FromAction(a.ActionId), a.ActionId, a.AgentId,
                    a.Schema, succeeded: true, reason: null);
                _world.Append(fact);
                facts.Add(fact);
            }
            return facts;
        }

        /// <summary>
        /// 朝会结束 —— 解冻世界 + 复位状态机到 <see cref="SimLoopState.Running"/>
        /// （ADR-0012 D4 / §4 时序图的 <c>EndCouncil()</c>）。
        ///
        /// <para>
        /// <b>本方法不推进 tick</b> —— 推进是 <see cref="RunDecay"/> 的职责，
        /// 与 <see cref="SimWorld.EndCouncil"/> 语义一致（只解冻，不推进）。
        /// </para>
        ///
        /// <para>
        /// <b>调用顺序</b>（由调用方掌控，本类不代劳）：
        /// <c>PlayerSubmit → WaitForStrategicCompletionAsync → RunImpact → EndCouncil → RunDecay</c>。
        /// 把 <c>RunImpact()</c> 放在 <c>EndCouncil()</c> <b>之前</b>是必须的 ——
        /// 解冻后 <c>_world.View</c> 即为非冻结快照，影响结算会读到玩家本不该看到的状态。
        /// </para>
        ///
        /// <para>
        /// <b>为什么必须有它</b>：状态机此前只有 <c>Running → Suspended → AwaitingAi</c> 两条边，
        /// <b>没有任何路径写回 <c>Running</c></b>。于是 <see cref="StepAsync"/> 与
        /// <see cref="SuspendForCouncil"/> 在一次朝会之后永久抛
        /// <see cref="SimConfigurationException"/> —— 一个 <see cref="SimLoop"/> 实例
        /// 只开得成一次朝会。
        /// </para>
        /// </summary>
        public void EndCouncil()
        {
            if (_state == SimLoopState.Running)
                throw new SimConfigurationException(
                    $"EndCouncil called in state {_state}, expected Suspended or AwaitingAi");

            _world.EndCouncil();
            _playerActions = null;
            _state = SimLoopState.Running;
        }

        /// <summary>阶段 ⑥ Decay —— 推进 tick（唯一失效 view 的地方）。</summary>
        public void RunDecay()
        {
            _world.Advance();
            _perceptionCache.InvalidateTick(_world.CurrentTick);
            _router.BeginTick(_world.CurrentTick);
            _submitter.BeginTick(_world.CurrentTick);
        }

        // ------------------------------------------------------------------
        // 朝会状态机
        // ------------------------------------------------------------------

        /// <summary>
        /// 进入朝会 —— **同步启动 AI 战略调度，不等玩家决策**（ADR-0012 D6）。
        ///
        /// <para>
        /// 副作用：① 冻结 view ② 启动 AI LLM 任务 ③ 状态置 Suspended。
        /// </para>
        /// </summary>
        public void SuspendForCouncil(CancellationToken ct = default)
        {
            if (_state != SimLoopState.Running)
                throw new SimConfigurationException(
                    $"SuspendForCouncil called in state {_state}, expected Running");

            _world.SnapshotForCouncil();     // 冻结 view
            _state = SimLoopState.Suspended;

            if (_strategic == null) return;  // 无战略层的游戏

            // 收集候选：LlmCapable（引擎硬过滤） + 触发条件（游戏制作者决定）
            var view = _world.View;
            var candidates = new List<IAgent>();
            foreach (var a in _registry.LlmCandidates())     // 已按 id 升序
            {
                if (_cadence.ShouldRunStrategic(a.Id, view))
                    candidates.Add(a);
            }

            if (candidates.Count == 0) return;

            // 立即启动，不等玩家。
            // 不包 Task.Run —— 那样会引入竞态（"同步启动"的语义要求调用返回时
            // RunAsync 已经被调用过一次）。实现方自行决定内部并发方式。
            _strategicTask = _strategic.RunAsync(candidates, _world, ct);
        }

        /// <summary>玩家提交决策 —— 与 AI 决策同等地位，进同一队列。</summary>
        public void PlayerSubmit(IReadOnlyList<ResolvedAction> actions)
        {
            if (_state != SimLoopState.Suspended)
                throw new SimConfigurationException(
                    $"PlayerSubmit called in state {_state}, expected Suspended");

            if (actions != null && actions.Count > 0)
                _submitter.SubmitRange(actions);

            _playerActions = actions ?? Array.Empty<ResolvedAction>();
            _state = SimLoopState.AwaitingAi;
        }

        /// <summary>
        /// 等待 AI 战略完成 —— 返回是否有 AI 动作入队。
        /// 玩家已提交且 AI 已完成时立即返回。
        /// </summary>
        public async Task<bool> WaitForStrategicCompletionAsync(CancellationToken ct)
        {
            if (_strategicTask == null) return false;

            IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>> result;
            try
            {
                result = await _strategicTask.ConfigureAwait(false);
            }
            finally
            {
                _strategicTask = null;
            }

            if (result == null || result.Count == 0) return false;

            // 稳定排序：agentId asc
            var keys = new List<int>(result.Keys);
            keys.Sort();
            foreach (var k in keys)
            {
                ct.ThrowIfCancellationRequested();
                var actions = result[k];
                if (actions == null || actions.Count == 0) continue;
                _submitter.SubmitRange(actions);
            }
            return true;
        }

        /// <summary>
        /// 完整 tick（无战略层的游戏）—— 一次性跑完五阶段。
        /// </summary>
        public async Task<int> StepAsync(CancellationToken ct = default)
        {
            if (_state != SimLoopState.Running)
                throw new SimConfigurationException($"StepAsync called in state {_state}");

            var delivered = RunRouting(_world.CurrentTick);
            var views = RunPerception(_world.CurrentTick, delivered);
            int n = await RunTacticalDecisionAsync(views, ct).ConfigureAwait(false);
            RunImpact();
            RunDecay();
            return n;
        }
    }
}