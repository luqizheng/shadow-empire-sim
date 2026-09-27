using System;

namespace ShadowEmpire.Sim
{
    /// <summary>一次双相位 tick 的结果（供断言与 UI 取数）。</summary>
    public sealed class PerceptionDecisionResult
    {
        public int Tick { get; set; }

        /// <summary>相位 1 交付的消息条数。</summary>
        public int Delivered { get; set; }

        /// <summary>相位 2 被调用的主体数。</summary>
        public int AgentsTicked { get; set; }

        /// <summary>本次 tick 中新落地的事件数（含相位 2 决策诱发的事件）。</summary>
        public int EventsOccurred { get; set; }

        public override string ToString()
        {
            return "T" + Tick
                + " 投递=" + Delivered
                + " 主体=" + AgentsTicked
                + " 新事件=" + EventsOccurred;
        }
    }

    /// <summary>
    /// 感知-决策闭环（ADR-0005 D8 双相位 tick + ADR-0006 D1/D7）。
    ///
    /// <para>
    /// <b>它补的是哪一段</b>：在它出现之前，<see cref="EventEngine"/> 只到
    /// <see cref="OccurredEvent"/> + 一个无人订阅的回调就断了 ——
    /// "事件发生"与"主体因此做决策"之间没有桥。本类就是那座桥：
    /// </para>
    ///
    /// <code>
    ///   事件落地 ──▶ Message ──▶ 按 tick 投递 ──▶ IAgent.OnPerception
    ///                     （相位 1 · 感知）
    ///                                              │
    ///                                              ▼
    ///   EventEngine.SubmitResolution ◀── 决议 ◀── IAgent.TickIntent
    ///                     （相位 2 · 意图）              │
    ///                                              ▼
    ///                                        新事件落地 ──▶ 回到起点（闭环）
    /// </code>
    ///
    /// <para>
    /// <b>两条纪律的内在保证</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item>agents/constraints.md §四.5 #8「任何'某主体知道了某件事'绕过 Message
    ///         直接读全局状态」= 不可能：主体只从 <see cref="PerceptionEvent"/> 收消息，
    ///         而 <see cref="PerceptionEvent"/> 只由 <see cref="MessageBus"/> 产出。</item>
    ///   <item>§四.5 #9「队列状态独立于 WorldHistory 存放」= 不可能：在途查询走
    ///         <see cref="WorldHistory.InFlightMessages"/>，是投影不是队列。</item>
    /// </list>
    ///
    /// <para>
    /// <b>接线方式</b>：构造时把 <see cref="EventEngine.OnEventOccurred"/> 接到
    /// <see cref="MessageBus.Publish"/>，于是"事件落地"自动产生消息 ——
    /// 这才是 ADR-0006 D1「传播不再有第二条路径」的机械保证。
    /// <b>每个 <see cref="EventEngine"/> 只应装配一个本类实例</b>（重复装配会重复入队，
    /// 由 <see cref="WorldHistory.RecordMessage"/> 的重复键检查报错拦下）。
    /// </para>
    /// </summary>
    public sealed class PerceptionDecisionLoop
    {
        private readonly EventEngine _engine;
        private readonly MessageBus _bus;

        public PerceptionDecisionLoop(EventEngine engine, MessageBus bus)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _bus = bus ?? throw new ArgumentNullException(nameof(bus));

            // 事件落地 → 入投递（ADR-0006 D1：唯一传播路径）
            _engine.OnEventOccurred += ev => _bus.Publish(ev);
        }

        public EventEngine Engine { get { return _engine; } }
        public MessageBus Bus { get { return _bus; } }

        /// <summary>
        /// 推进到指定 tick：先让到期计划落地（产生事件 + 消息），再跑双相位 tick。
        ///
        /// <para>
        /// 顺序很关键：<see cref="EventEngine.AdvanceTo"/> 落地的事件会立即入投递；
        /// 若其延迟为 0（亲见 / 同城），同一 tick 的相位 1 就能把它交到主体手上 ——
        /// 这就是 S-D-01「势力层立刻知道」的机械形态。
        /// </para>
        /// </summary>
        public PerceptionDecisionResult AdvanceTo(int tick)
        {
            _engine.AdvanceTo(tick);
            return TickTo(tick);
        }

        /// <summary>
        /// 双相位 tick（ADR-0005 D8）：
        /// 相位 1 感知（投递到期消息）→ 相位 2 意图（各主体产出决议）。
        ///
        /// <para>
        /// 相位 2 中主体通过 <see cref="EventEngine.SubmitResolution"/> 提交决议，
        /// 该决议按 ADR-0008 变成计划态；它在未来的某个 tick 到期时落地成新事件，
        /// 再经本循环回到相位 1 —— 闭环由此合上。
        /// </para>
        /// </summary>
        public PerceptionDecisionResult TickTo(int tick)
        {
            int occurredBefore = _engine.Occurred.Count;

            // ---- 相位 1 · 感知（ADR-0006 D2/D8）----
            int delivered = _bus.DeliverDue(tick);

            // ---- 相位 2 · 意图（ADR-0005 D8）----
            var ordered = _bus.ListenersInStableOrder();
            int ticked = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                var agent = ordered[i].Agent;
                if (agent == null) continue;

                // 先告知真实绝对 tick（ITickAwareAgent · 可选），再进入意图相位
                var tickAware = agent as ITickAwareAgent;
                if (tickAware != null) tickAware.OnTick(tick);

                agent.TickIntent(tick);
                ticked++;
            }

            return new PerceptionDecisionResult
            {
                Tick = tick,
                Delivered = delivered,
                AgentsTicked = ticked,
                EventsOccurred = _engine.Occurred.Count - occurredBefore,
            };
        }
    }
}
