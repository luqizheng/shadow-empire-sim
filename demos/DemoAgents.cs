// DemoAgents.cs · ShadowEmpire.Sim.Demos · 主体实现 + 驱动装饰器
//
// 引擎对主体只有 5 个成员的最小面（IAgent）+ 2 个可选的 LLM 资格标记
// （ILlmCapableAgent）。本文件把这两个接口接上，并把主体的"意图"接回
// EventRouter —— 注意：主动发信是**主体自己的决定**，引擎不代劳。

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Demos
{
    /// <summary>
    /// demo 主体 —— 最小面实现。
    ///
    /// <para>
    /// <b>LlmCapable</b>：只有 2 / 3 为 true；<b>IsPlayer</b>：只有 1 为 true。
    /// <see cref="AgentRegistry"/> 据此在装配期就过滤出 LLM 候选集 —— 引擎硬过滤，
    /// demo 无法绕过。
    /// </para>
    /// </summary>
    public sealed class DemoAgent : IAgent, ILlmCapableAgent
    {
        private readonly EventRouter _router;
        private readonly DemoScenario _scenario;

        public DemoAgent(DemoHouse house, int worldSeed, EventRouter router, DemoScenario scenario)
        {
            if (house == null) throw new ArgumentNullException(nameof(house));
            if (router == null) throw new ArgumentNullException(nameof(router));
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));

            House = house;
            _router = router;
            _scenario = scenario;

            Catalog = new BehaviorCatalog();
            Catalog.Add();     // demo 的行为目录内容调用方自定；引擎只观察 Count
            Catalog.Add();

            // 分域流："agent.<id>.tactical" —— 与 SimRngWarmer 的命名一致
            RngStream = new SimRNG(worldSeed, "agent." + house.AgentId + ".tactical");

            Perceived = new List<PerceptionEvent>();
            Sent = new List<MessageEnvelope>();
        }

        public int Id { get { return House.AgentId; } }

        public DemoHouse House { get; private set; }

        public BehaviorCatalog Catalog { get; private set; }

        public SimRNG RngStream { get; private set; }

        public bool LlmCapable { get { return House.LlmCapable; } }

        public bool IsPlayer { get { return House.IsPlayer; } }

        /// <summary>感知流水（调用方观察 subject 的唯一入口就是投递）。</summary>
        public List<PerceptionEvent> Perceived { get; private set; }

        /// <summary>本主体发出的信封。</summary>
        public List<MessageEnvelope> Sent { get; private set; }

        /// <summary>
        /// 感知入口（相位 1 · 投递抵达时调用）。
        /// <c>PerceptionEvent.Message</c> 是 <c>MessageBus</c> 路径的契约；
        /// SimLoop 路径下留 null（引擎不解析载荷）。
        /// </summary>
        public void OnPerception(PerceptionEvent evt)
        {
            Perceived.Add(evt);
        }

        /// <summary>
        /// 意图入口（相位 2 · tick 推进时调用）—— 主体自己决定要不要发信。
        ///
        /// <para>
        /// 收件人与到达时间**不由主体决定**：主体只声明"发什么 kind"，
        /// <c>IRoutePlanner</c> 裁决投给谁、什么时候到。
        /// </para>
        /// </summary>
        public void TickIntent(int tick)
        {
            foreach (var beat in _scenario.BeatsAt(tick))
            {
                if (beat.Actor != Id) continue;

                var payload = PayloadRef.Empty(beat.PayloadSchema);
                IReadOnlyList<MessageEnvelope> issued =
                    _router.Send(Id, beat.Kind, payload, TrustLevel.High, CauseRef.None);
                Sent.AddRange(issued);

                _scenario.SendLog.Add(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "[t{0}] 主体{1}({2}) 发出 {3}/{4} → {5} 份副本　（{6}）",
                    tick, Id, House.Name, beat.Kind, beat.PayloadSchema, issued.Count, beat.Note));
            }
        }
    }

    /// <summary>
    /// 驱动装饰器 —— 在引擎的 <see cref="BuiltinAiDriver"/> 外面套一层，
    /// 只为把"这次谁产出了什么动作"记下来给打印用。
    ///
    /// <para>
    /// <b>不改变行为</b>：内层节点表由调用方给出（RelationDrivenNode + IdleNode），
    /// 排序仍是引擎的 (Priority asc, Id asc)。因为内层的 Task 已完成，
    /// <c>await</c> 不会切线程 —— 打印顺序仍然完全确定。
    /// </para>
    /// </summary>
    public sealed class TracingAiDriver : IAiDriver
    {
        private readonly IAiDriver _inner;

        public TracingAiDriver(IAiDriver inner)
        {
            if (inner == null) throw new ArgumentNullException(nameof(inner));
            _inner = inner;
        }

        public int OwningAgentId { get { return _inner.OwningAgentId; } }

        /// <summary>最近一次决策产出的动作（按引擎的稳定序）。</summary>
        public IReadOnlyList<ResolvedAction> Last { get; private set; }

        /// <summary>最近一次决策时该主体看到的发件人列表。</summary>
        public IReadOnlyList<int> LastObservedFrom { get; private set; }

        public async Task<IReadOnlyList<ResolvedAction>> DecideAsync(
            PerceptionView view, CancellationToken ct)
        {
            LastObservedFrom = view.ObservedFrom;
            var actions = await _inner.DecideAsync(view, ct).ConfigureAwait(false);
            Last = actions;
            return actions;
        }
    }
}
