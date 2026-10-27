// Seams.cs · SimBench · 调用方侧接缝实现
//
// 引擎不给默认实现（硬约束 4 / S-1 / S-3），所以栈二的每一个接缝都必须由
// **本项目自己**提供。形状照抄 docs/engine/seams.md §4.1 与活体参考
// verify/ShadowEmpire.WarCore/Battle.cs:116-138。
//
// 本文件只做一件事：把"一个真实游戏会做的事"压到最低可测成本，
// 让计时段里剩下的几乎全是**引擎自身**的花费。
//
// 两条自律（写在这里是为了让读数可被质疑时知道边界在哪）：
//   1. 一切随机走 SimRNG（硬约束 2），且流在装配期一次建好、长期持有。
//   2. 接缝内部不分配：ImpactResult / FieldChange[] / PayloadRef 都复用同一份。
//      引擎侧每动作**必然**产生的分配（FieldPath 字符串拼接、ActionResolvedFact、
//      StateChangedFact、PerceptionView 闭包……）一个都没被消掉 —— 它们就是要测的东西。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ShadowEmpire.Sim;

namespace SimBench
{
    // ====================================================================
    // 主体与目标
    // ====================================================================

    /// <summary>基准用的动作 schema（调用方词汇，引擎不解析）。</summary>
    internal static class Schema
    {
        public const string Work = "bench.work";
    }

    /// <summary>
    /// 主体（行为切面）。决策走 <see cref="BenchDriver"/>（IAiDriver，SimLoop 阶段③），
    /// 所以 <see cref="TickIntent"/> 不产出动作 —— 与 WarCore 的装配一致。
    /// </summary>
    internal sealed class BenchAgent : IAgent
    {
        private int _perceptions;

        public int Id { get; private set; }
        public BehaviorCatalog Catalog { get; private set; }

        /// <summary>分域流，装配期一次建好、长期持有（重建即破坏可复现性）。</summary>
        public SimRNG RngStream { get; private set; }

        /// <summary>本主体累计收到的投递副本数（路由阶段的正确性对照计数）。</summary>
        public int Perceptions { get { return _perceptions; } }

        public BenchAgent(int id, int worldSeed)
        {
            Id = id;
            var catalog = new BehaviorCatalog();
            catalog.Add();
            Catalog = catalog;
            RngStream = new SimRNG(worldSeed,
                "agent." + id.ToString(CultureInfo.InvariantCulture) + ".impact");
        }

        public void OnPerception(PerceptionEvent evt) { _perceptions++; }

        public void TickIntent(int tick) { /* 决策由 IAiDriver 承担，见 BenchDriver */ }
    }

    /// <summary>
    /// 可影响世界的主体（身份切面）。<c>Id</c> 必须是**数字字符串** ——
    /// docs/engine/seams.md §4.1 坑②：传非数字 → 动作标失败且不调 ApplyImpact，
    /// 而世界史照样多一条事实。字符串在构造期定好，tick 内零格式化。
    /// </summary>
    internal sealed class BenchUnit : ITarget
    {
        public int NumberId { get; private set; }
        public string Id { get; private set; }

        /// <summary>被结算改写的状态。变化才写事实（Before != After）。</summary>
        public float Value;

        public BenchAgent Agent { get; private set; }

        public BenchUnit(int numberId, BenchAgent agent)
        {
            NumberId = numberId;
            Id = numberId.ToString(CultureInfo.InvariantCulture);
            Agent = agent;
            Value = 0f;
        }
    }

    // ====================================================================
    // 决策接缝：每主体每 tick 恰好 1 个 ResolvedAction
    // ====================================================================

    /// <summary>
    /// 战术驱动。<b>为什么走 IAiDriver 而不是直接 new ActionSubmitter()</b>：
    /// SimLoop 阶段③ 才是生产路径（阶段③ 产动作 → 阶段④ 统一结算），
    /// 直接怼 submitter 会把排序 / 批量提交 / 稳定序全部绕过去，测的就不是栈二了。
    ///
    /// <para>Task 缓存：<c>Task.FromResult</c> 每 tick 一次分配纯属基准噪声，
    /// 故在构造期建一次、长期复用。引擎侧对该 Task 的 await 语义不变。</para>
    /// </summary>
    internal sealed class BenchDriver : IAiDriver
    {
        private readonly ResolvedAction[] _actions = new ResolvedAction[1];
        private readonly Task<IReadOnlyList<ResolvedAction>> _completed;
        private int _actionSeq;

        public int OwningAgentId { get; private set; }

        /// <summary>被调次数 —— 用来证明"每 tick 每主体恰好 1 个动作"不是空话。</summary>
        public int Calls { get; private set; }

        public BenchDriver(BenchAgent agent)
        {
            OwningAgentId = agent.Id;
            _actions[0] = new ResolvedAction
            {
                AgentId = agent.Id,
                Schema = Schema.Work,
                Payload = string.Empty,
            };
            _completed = Task.FromResult<IReadOnlyList<ResolvedAction>>(_actions);
        }

        public Task<IReadOnlyList<ResolvedAction>> DecideAsync(
            PerceptionView view, CancellationToken ct)
        {
            Calls++;
            _actions[0].ActionId = ++_actionSeq;
            return _completed;
        }
    }

    // ====================================================================
    // 影响接缝
    // ====================================================================

    /// <summary>动作 → 冲击事件。目标 = 动作主体自己（数字字符串）。</summary>
    internal sealed class BenchTranslator : IActionTranslator
    {
        private readonly BenchUnit[] _units;

        public BenchTranslator(BenchUnit[] units) { _units = units; }

        public ImpactEvent Translate(ResolvedAction action, WorldView view)
        {
            return new ImpactEvent
            {
                Type = 1,
                TargetId = _units[action.AgentId].Id,
                Intensity = 1f,
                Source = EventSource.SimEngineTrigger,
                TickNumber = view.At,
            };
        }
    }

    /// <summary>
    /// 数值裁决。改写 <see cref="BenchUnit.Value"/> 并返回 1 条 <see cref="FieldChange"/>
    /// → 每个动作在栈二里落 **2 条事实**（ActionResolvedFact + StateChangedFact）。
    ///
    /// <para><b>Calls 是必读计数</b>：seams.md §4.1 坑② 要求"必须同时暴露
    /// 调用次数与事实条数两个计数"。只看事实条数会把"静默失败"误读成在工作。</para>
    /// </summary>
    internal sealed class BenchResolver : IImpactResolver
    {
        private const string FieldName = "value";
        private const string Verdict = "bench";

        private readonly FieldChange[] _changes = new FieldChange[1];
        private readonly ImpactResult _result = new ImpactResult();

        /// <summary>ApplyImpact 实际被调用的次数（正确性对照计数）。</summary>
        public int Calls { get; private set; }

        public ImpactResult ApplyImpact(ITarget target, ImpactEvent impact)
        {
            Calls++;
            var unit = (BenchUnit)target;

            float before = unit.Value;
            // 分域流抖动 —— 唯一随机源，且流长期持有
            float delta = impact.Intensity + unit.Agent.RngStream.NextFloat(-0.5f, 0.5f);
            if (delta == 0f) delta = 1f;          // 保证必变 → 必写 StateChangedFact
            float after = before + delta;
            if (after > 1000f || after < -1000f) after = 0f;   // 防止 f32 精度塌陷
            unit.Value = after;

            _changes[0] = new FieldChange(FieldName, before, after);
            _result.TargetId = unit.Id;
            _result.Type = impact.Type;
            _result.Verdict = Verdict;
            _result.Changes = _changes;
            return _result;
        }
    }

    /// <summary>int agentId → ITarget。越界返回 null（动作会标失败，不静默）。</summary>
    internal sealed class BenchTargets : ITargetLookup
    {
        private readonly BenchUnit[] _units;

        public BenchTargets(BenchUnit[] units) { _units = units; }

        public ITarget Get(int agentId)
        {
            if (agentId < 0 || agentId >= _units.Length) return null;
            return _units[agentId];
        }
    }

    // ====================================================================
    // 路由 / 节奏
    // ====================================================================

    /// <summary>
    /// 收件人裁决。收件人 = (from+1, from+2, …) 的 fanout 个后继（确定、无重复 ——
    /// EventRouter.Send 对重复收件人直接抛错）。延迟 0~1 tick 走分域流。
    /// </summary>
    internal sealed class BenchRouter : IRoutePlanner
    {
        private readonly InFlightQueue _inFlight;
        private readonly SimRNG _rng;
        private readonly int _agentCount;
        private readonly int _fanout;
        private readonly List<RoutedRecipient> _buf = new List<RoutedRecipient>();

        // 我们自己发出去的 (recipient, arrivesAt) 去重集合 —— 精确等于
        // InFlightQueue._byRecipient 里的**键**个数（见下方说明），用来验证
        // "键数与消息条数无关"这个结构性结论。
        private readonly HashSet<ulong> _indexKeys = new HashSet<ulong>();

        public int IndexKeyCount { get { return _indexKeys.Count; } }
        public int EnvelopeCount { get; private set; }

        public BenchRouter(InFlightQueue inFlight, int worldSeed, int agentCount, int fanout)
        {
            _inFlight = inFlight;
            _agentCount = agentCount;
            _fanout = fanout;
            _rng = new SimRNG(worldSeed, "bench.route");
        }

        public IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view)
        {
            _buf.Clear();
            for (int k = 1; k <= _fanout; k++)
            {
                int to = envelope.From + k;
                if (to >= _agentCount) to -= _agentCount;
                if (to == envelope.From) continue;         // 只有 1 个主体时避免自投重复
                int delay = _rng.NextInt(0, 2);            // 半开区间 [0,2) → 0 或 1
                int arrives = envelope.IssuedAt + delay;
                _indexKeys.Add(IndexKey(to, arrives));
                EnvelopeCount++;
                _buf.Add(new RoutedRecipient(to, arrives, TrustLevel.Medium));
            }
            if (_buf.Count == 0)
            {
                _indexKeys.Add(IndexKey(envelope.From, envelope.IssuedAt));
                EnvelopeCount++;
                _buf.Add(new RoutedRecipient(envelope.From, envelope.IssuedAt, TrustLevel.Medium));
            }
            return _buf;
        }

        public IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view)
        {
            return _inFlight.Pull(recipient, at);
        }

        // 复制 InFlightQueue.MakeKey 的键布局：recipient(32) | arrivesAt(16) | idLow16(16)。
        // ⚠ MessageId.NewId 把 (ushort)Fnv1a16(worldSeed,"msg") 放在**低 16 位**，
        //   而那是**整个世界常量**。所以 idLow16 段对每条消息都相同 ——
        //   索引退化成 (recipient, arrivesAt) 分桶，键数与消息条数**无关**。
        private static ulong IndexKey(int recipient, int arrivesAt)
        {
            return unchecked(((ulong)(uint)recipient << 32) | ((ulong)(ushort)arrivesAt << 16));
        }
    }

    /// <summary>永远不挂起朝会、永远不跑战略层（无 LLM）。</summary>
    internal sealed class BenchCadence : IStrategicCadence
    {
        public int StrategicIntervalTicks { get { return 7; } }
        public bool IsPlayerSuspended(int tick) { return false; }
        public bool ShouldRunStrategic(int agentId, WorldView view) { return false; }
        public bool IsStrategicTick(int tick) { return false; }
    }
}
