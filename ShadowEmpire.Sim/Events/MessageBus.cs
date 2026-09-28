using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 一个 listener 的登记项（ADR-0006 D4/D12）。
    ///
    /// <para>
    /// <b>为什么 tier 在登记项上而不是 <see cref="IAgent"/> 上</b>：
    /// 渗透度是"这条投递通道的档位"，属投递层属性；而 <see cref="IAgent"/> 是决策主体
    /// 契约（ADR-0005 D1）。把 tier 塞进 IAgent 会让决策接口承担投递语义 ——
    /// 且同一个 listenerId 在不同事件上的可见档位可能不同（D4 的标尺是事件属性 × 接收者属性）。
    /// 保持 IAgent 不动也符合最小改动半径（agents/workflow.md §十 #3）。
    /// </para>
    /// </summary>
    public sealed class ListenerRegistration
    {
        /// <summary>机制中立的 listener 标识（<see cref="ITarget"/> · 2026-XX 抽象清理）。</summary>
        public ITarget Listener { get; set; }

        public ListenerTier Tier { get; set; }

        /// <summary>该 listener 的决策主体。null = 只登记可见性、不接投递（如纯观察者）。</summary>
        public IAgent Agent { get; set; }

        public ListenerRegistration() { }

        public ListenerRegistration(ITarget listener, ListenerTier tier, IAgent agent)
        {
            Listener = listener;
            Tier = tier;
            Agent = agent;
        }
    }

    /// <summary>
    /// 事件总线（ADR-0006 D1/D4/D7/D8）。
    ///
    /// <para>
    /// <b>职责</b>：
    /// </para>
    /// <list type="number">
    ///   <item>事件落地 → 为每个可见 listener 生成一条 <see cref="Message"/>（D1 事件/消息分离）</item>
    ///   <item>入队判定 <c>tier ≥ secrecy</c> + 自涉豁免（D4）</item>
    ///   <item>延迟 / 保真度一律查表（D3，禁解析式）</item>
    ///   <item>入队即写世界史（D7，在途 = 投影）</item>
    ///   <item>按 tick 投递，稳定序出队（D8）</item>
    /// </list>
    ///
    /// <para>
    /// <b>不负责</b>（本桥未实现，属后续批次）：
    /// </para>
    /// <list type="bullet">
    ///   <item>幕僚议程门槛 <c>P(e) ≥ T(e,s)</c>（D5 · 中止/例会四段）</item>
    ///   <item>中断配额 36 次/局（D6）</item>
    ///   <item>无界增殖三闸与事件 TTL（D9）</item>
    ///   <item>涟漪密度五档（D10）</item>
    ///   <item>地理距离项 <c>(1 + distCoef × 距离)</c>（D3 公式第二项）—— 本桥只实现"渠道基准 + 机密乘子"。
    ///         ⚠️ 2026-09-26 更正：原注写"种子尚无城市坐标"**不准确** ——
    ///         <c>§二十二 v0.5 §1.4</c> **已有 5 档位置关系表**（Q6 已裁 = A），距离项**有表可查**；
    ///         真正缺的是 <c>data/seed</c> 里的**城市实体**（城名 + 大区 · 25 城 / 6 大区）</item>
    ///   <item><c>fidelity.&lt;listenerId&gt;</c> 保真度抽样域（D8 注册表第 3 项）——
    ///         当前保真度 = 基准 × 档位乘子，为确定性查表；抽样待 D5 批次</item>
    /// </list>
    /// </summary>
    public class MessageBus
    {
        private readonly WorldHistory _history;
        private readonly DeliveryTable _table;
        private readonly IMessageRouting _routing;
        private readonly int _worldSeed;

        private readonly List<ListenerRegistration> _listeners = new List<ListenerRegistration>();

        /// <summary>
        /// 每个 listener 一个持久的投递抖动流（ADR-0006 D8 · 域名 <c>deliver.&lt;listenerId&gt;</c>）。
        /// **必须持久**：每次调用新建会从同一初值开始，抖动恒等（承 SimRuntime 人物生成流的同款教训）。
        /// </summary>
        private readonly Dictionary<string, SimRNG> _deliverStreams =
            new Dictionary<string, SimRNG>();

        /// <summary>
        /// 已发布事件的本场缓存 —— 仅为把 <see cref="OccurredEvent"/> 交给 listener 时取内容用。
        /// 注意：**不是队列状态**（队列是 <see cref="WorldHistory"/> 的投影，见 D7）。
        /// </summary>
        private readonly Dictionary<int, OccurredEvent> _publishedEvents =
            new Dictionary<int, OccurredEvent>();

        public MessageBus(
            WorldHistory history,
            DeliveryTable table,
            IMessageRouting routing,
            int worldSeed)
        {
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _table = table ?? throw new ArgumentNullException(nameof(table));
            _routing = routing ?? throw new ArgumentNullException(nameof(routing));
            _worldSeed = worldSeed;
        }

        // ====================================================================
        // 登记
        // ====================================================================

        public IReadOnlyList<ListenerRegistration> Listeners
        {
            get { return _listeners.AsReadOnly(); }
        }

        /// <summary>
        /// 登记一个 listener（按 ITarget 接口）。
        /// 同一 id 重复登记 = 调用方 bug，报错不静默覆盖。
        /// </summary>
        public void Register(ITarget listener, ListenerTier tier, IAgent agent)
        {
            if (listener == null || string.IsNullOrEmpty(listener.Id))
                throw new ArgumentException("listener.Id 不得为空（ADR-0006 D1）", nameof(listener));
            if (Find(listener.Id) != null)
                throw new InvalidOperationException(
                    "重复登记 listener：" + listener.Id + "（ADR-0006 D12：一主体一 listener）");
            _listeners.Add(new ListenerRegistration(listener, tier, agent));
        }

        public ListenerRegistration Find(string listenerId)
        {
            for (int i = 0; i < _listeners.Count; i++)
            {
                if (string.Equals(_listeners[i].Listener?.Id, listenerId, StringComparison.Ordinal))
                    return _listeners[i];
            }
            return null;
        }

        /// <summary>
        /// 按 listener.Id **字符串序**返回登记项 —— 与注册顺序无关（ADR-0006 D8）。
        /// 供双相位 tick 的第 2 相位迭代用（ADR-0005 D8）。
        /// </summary>
        public List<ListenerRegistration> ListenersInStableOrder()
        {
            var list = new List<ListenerRegistration>(_listeners);
            list.Sort((a, b) => string.CompareOrdinal(a.Listener?.Id ?? "", b.Listener?.Id ?? ""));
            return list;
        }

        // ====================================================================
        // 第 1 段 · 入队（事件落地时调用）
        // ====================================================================

        /// <summary>
        /// 事件落地 → 为每个可见 listener 生成一条消息并入史（ADR-0006 D1/D4/D7/D8）。
        ///
        /// <para>
        /// <b>入队判定（D4）</b>：<c>listenerTier ≥ event.secrecy</c>；
        /// <b>例外</b>：发起者无条件入队（自涉豁免）—— "我做的事我不用等报纸"。
        /// </para>
        ///
        /// <para>
        /// <b>一条事件对 5 档听众产生 5 条 Message</b>，各自 tArrive 与 fidelity 独立。
        /// 这是"信息残缺"（P1）的物理基础。
        /// </para>
        /// </summary>
        public List<Message> Publish(OccurredEvent ev)
        {
            if (ev == null) throw new ArgumentNullException(nameof(ev));

            _publishedEvents[ev.Id] = ev;

            var produced = new List<Message>();

            // 稳定序迭代：与注册顺序无关（D8）
            var ordered = ListenersInStableOrder();
            for (int i = 0; i < ordered.Count; i++)
            {
                var listener = ordered[i];

                // D4 自涉豁免：发起者无条件入队
                bool selfInvolved = ev.Initiator != null
                    && string.Equals(ev.Initiator.Id, listener.Listener?.Id, StringComparison.Ordinal);

                // D4 入队判定
                if (!selfInvolved && (int)listener.Tier < ev.Secrecy) continue;

                // D3 渠道路由（游戏层策略）——null = 该渠道不可达，本消息不投递
                DeliveryChannel? channel = _routing.ChannelFor(ev, listener.Listener?.Id, listener.Tier);
                if (channel == null) continue;

                var msg = BuildMessage(ev, listener, channel.Value);
                _history.RecordMessage(msg);
                produced.Add(msg);
            }

            return produced;
        }

        private Message BuildMessage(OccurredEvent ev, ListenerRegistration listener, DeliveryChannel channel)
        {
            var rule = _table.Get(channel);
            string listenerId = listener.Listener?.Id;

            // 延迟抖动：deliver.<listenerId> 域（NextInt 为半开区间 [min,max)，故上界 +1）
            SimRNG rng = DeliverStream(listenerId);
            int baseDelay = rng.NextInt(rule.DelayMinTicks, rule.DelayMaxTicks + 1);

            // D3：delay = delayBase[渠道] × (1 + secrecySlowdown[secrecy])
            int delay = (int)Math.Round(
                baseDelay * _table.SecrecyDelayMultiplier(ev.Secrecy),
                MidpointRounding.AwayFromZero);
            if (delay < 0) delay = 0;

            // D3：fidelity = fidelityBase[渠道] × listenerDecay[听众档]
            double fidelity = rule.FidelityBase * _table.TierFidelityMultiplier(listener.Tier);
            if (fidelity < 0.0) fidelity = 0.0;
            if (fidelity > 1.0) fidelity = 1.0;

            return new Message
            {
                EventId = ev.Id,
                ListenerId = listenerId,
                TOccur = ev.TOccur,
                TArrive = ev.TOccur + delay,
                Fidelity = fidelity,
                Channel = channel,
            };
        }

        private SimRNG DeliverStream(string listenerId)
        {
            SimRNG stream;
            if (!_deliverStreams.TryGetValue(listenerId, out stream))
            {
                stream = new SimRNG(_worldSeed, "deliver." + listenerId);
                _deliverStreams[listenerId] = stream;
            }
            return stream;
        }

        // ====================================================================
        // 第 2 段 · 投递（按 tick 推进时调用 · ADR-0005 D8 相位 1）
        // ====================================================================

        /// <summary>
        /// 把 <c>tArrive ≤ tick</c> 且未投递的消息交到 listener 手上，返回投递条数。
        ///
        /// <para>
        /// 出队顺序 = <c>(tArrive, listenerId 序数, eventId)</c> 稳定序（D8），
        /// 由 <see cref="WorldHistory.DueMessages"/> 保证。
        /// </para>
        ///
        /// <para>
        /// <b>先记账再交付</b>：投递台账先追加，再调用 <see cref="IAgent.OnPerception"/>。
        /// 理由 = 保证"至多一次"的可复现性（若反序且回调抛错，重跑会重复投递）。
        /// listener 已注销（找不到登记项）时仍记账 —— 否则该消息会被
        /// <see cref="WorldHistory.DueMessages"/> 永久返回，形成死循环。
        /// </para>
        /// </summary>
        public int DeliverDue(int tick)
        {
            var due = _history.DueMessages(tick);
            int delivered = 0;

            for (int i = 0; i < due.Count; i++)
            {
                var msg = due[i];

                // 投递本身是世界史事实（D7 · append-only）
                _history.RecordMessageDelivered(msg.EventId, msg.ListenerId, tick);
                delivered++;

                var listener = Find(msg.ListenerId);
                if (listener == null || listener.Agent == null) continue;

                OccurredEvent ev;
                _publishedEvents.TryGetValue(msg.EventId, out ev);

                listener.Agent.OnPerception(new PerceptionEvent
                {
                    Tick = tick,
                    Payload = ev,
                    Message = msg,
                });
            }

            return delivered;
        }

        // ====================================================================
        // 只读查询（全部是 WorldHistory 的投影 · D7）
        // ====================================================================

        /// <summary>在途消息（已发生、未抵达）—— "消息在路上"（D7 · S-D-02）。</summary>
        public List<Message> InFlight(int tick)
        {
            return _history.InFlightMessages(tick);
        }

        /// <summary>某 listener 在途 / 已投递的完整消息视图（供漏报可见 D11 与 UI）。</summary>
        public List<Message> MessagesFor(string listenerId, int tick)
        {
            var all = _history.GetAllMessages();
            var list = new List<Message>();
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].ListenerId, listenerId, StringComparison.Ordinal))
                    list.Add(all[i]);
            }
            return list;
        }
    }
}
