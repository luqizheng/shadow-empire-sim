using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // 投递层 · 数据形状（ADR-0006 D1 / D3 / D4 / D8）
    //
    // 本文件只定义"消息长什么样 + 投递参数表长什么样"，不含调度。
    // 调度（入队 / 到期投递 / 在途投影）在 MessageBus.cs。
    //
    // 承重墙（agents/constraints.md §四.5 #8）：
    //   任何"某主体知道了某件事"都必须由一条 Message 承载，
    //   不得绕过总线直接读全局状态。本文件是那条"唯一路径"的载体。
    // ============================================================================

    /// <summary>
    /// 投递渠道（ADR-0006 D3 · 1911-1937 技术条件下的默认表）。
    ///
    /// 数值（延迟区间 / 保真度基准）**不进代码**，进 `data/tuning/*.json`（公理 1）。
    /// 本枚举只是渠道的**身份**，不是它的参数。
    /// </summary>
    public enum DeliveryChannel
    {
        /// <summary>亲见 / 同城。</summary>
        Direct,

        /// <summary>电报（有电报局的城市）。</summary>
        Telegraph,

        /// <summary>报纸（通商口岸 / 省会）。</summary>
        Newspaper,

        /// <summary>私人信函 / 信使（跨省）。</summary>
        Courier,

        /// <summary>口耳相传（边远 / 乡村）。</summary>
        WordOfMouth,
    }

    /// <summary>
    /// 听众档（ADR-0006 D4 · 与事件机密程度**共用同一 0-4 标尺**）。
    ///
    /// 入队判定：<c>listenerTier &gt;= event.secrecy</c>
    /// 例外：发起者与共谋者无条件入队（自涉豁免）。
    ///
    /// 注意：这不是"重要性排序"，是"渗透度排序"——同一把尺子的另一端。
    /// </summary>
    public enum ListenerTier
    {
        /// <summary>0 · 平民聚合层。</summary>
        Populace = 0,

        /// <summary>1 · 普通成员。</summary>
        OrdinaryMember = 1,

        /// <summary>2 · VIP 人物。</summary>
        Vip = 2,

        /// <summary>3 · 势力核心 / 家族主事 / 党派领袖。</summary>
        FactionCore = 3,

        /// <summary>4 · 间谍网 / 守夜司。</summary>
        Spymaster = 4,
    }

    /// <summary>
    /// 消息 = 一次事件抵达**某一个** listener 的副本（ADR-0006 D1）。
    ///
    /// 同一事件对 N 个可见 listener 产生 N 条 Message，各自有独立的
    /// <see cref="TArrive"/> 与 <see cref="Fidelity"/>。
    ///
    /// 本类同时是 ADR-0006 D7 的 <c>MessageNode</c> —— 入队即进
    /// <see cref="WorldHistory"/>（在途消息是世界史的**投影**，不是独立队列）。
    /// </summary>
    public class Message
    {
        /// <summary>源事件 id（对应 <see cref="OccurredEvent.Id"/>）。</summary>
        public int EventId { get; set; }

        /// <summary>接收者 id（与 <see cref="SubjectRef.Id"/> 同一命名空间）。</summary>
        public string ListenerId { get; set; }

        /// <summary>抵达 tick（绝对值）= tOccur + delay(渠道, 机密, 抖动)。</summary>
        public int TArrive { get; set; }

        /// <summary>到达保真度 0-1（= fidelityBase[渠道] × tierFidelityMul[听众档]）。</summary>
        public double Fidelity { get; set; }

        /// <summary>抵达渠道。</summary>
        public DeliveryChannel Channel { get; set; }

        /// <summary>
        /// 事件发生 tick（绝对值）。
        ///
        /// <para>
        /// <b>修订留痕（2026-09-25 · 桥实现）</b>：ADR-0006 D1 枚举 Message 字段时
        /// 只列了 5 个（eventId / listenerId / tArrive / fidelity / channel），
        /// <b>不含 tOccur</b>。但同 ADR 的 <b>D7</b> 把在途消息定义为
        /// <c>投影查询(tOccur ≤ now &lt; tArrive)</c> —— 缺了 tOccur 这条查询
        /// 必须回读事件表才能成立，D7 的"纯投影"就名不副实。
        /// 故本字段是 <b>D7 的必要补全</b>，非新增语义。
        /// </para>
        /// </summary>
        public int TOccur { get; set; }

        /// <summary>该消息在 <paramref name="tick"/> 是否仍"在路上"（ADR-0006 D7）。</summary>
        public bool IsInFlightAt(int tick)
        {
            return TOccur <= tick && tick < TArrive;
        }

        /// <summary>投递台账的去重键（eventId + listenerId 唯一）。</summary>
        public string Key
        {
            get { return EventId + ":" + (ListenerId ?? ""); }
        }

        public Message() { }

        public Message Clone()
        {
            return new Message
            {
                EventId = EventId,
                ListenerId = ListenerId,
                TArrive = TArrive,
                Fidelity = Fidelity,
                Channel = Channel,
                TOccur = TOccur,
            };
        }
    }

    /// <summary>
    /// 单个渠道的投递参数（ADR-0006 D3）。
    /// 延迟与保真度**一律查表**，禁止解析式（ADR-0001 D4 禁超越函数）。
    /// </summary>
    public sealed class DeliveryChannelRule
    {
        public DeliveryChannel Channel { get; set; }

        /// <summary>基础延迟下限（tick 计数；调用方按自身 tick 密度换算物理时长）。</summary>
        public int DelayMinTicks { get; set; }

        /// <summary>基础延迟上限（tick 计数，含）。</summary>
        public int DelayMaxTicks { get; set; }

        /// <summary>保真度基准 0-1。</summary>
        public double FidelityBase { get; set; }

        public DeliveryChannelRule() { }

        public DeliveryChannelRule(
            DeliveryChannel channel, int delayMinTicks, int delayMaxTicks, double fidelityBase)
        {
            Channel = channel;
            DelayMinTicks = delayMinTicks;
            DelayMaxTicks = delayMaxTicks;
            FidelityBase = fidelityBase;
        }
    }

    /// <summary>
    /// 投递参数表（ADR-0006 D3 + D8 · 数值来自 <c>data/tuning/*.json</c>，公理 1）。
    ///
    /// <para>
    /// <b>时间口径（ADR-0001）</b>：<c>delay</c> 一律为 <b>tick 计数</b>，引擎不感知
    /// tick 的物理时长，调用方须按自身 tick 密度自行换算。
    /// </para>
    ///
    /// <para>
    /// 三条约束（ADR-0006 D3）：
    /// </para>
    /// <list type="number">
    ///   <item><c>delay</c> / <c>fidelity</c> 一律查表，禁解析式（不作 <c>decay^(t−t_m)</c>）；</item>
    ///   <item><c>fidelity</c> 是"三档置信度"（≥0.7 / 0.4-0.7 / &lt;0.4）的来源；</item>
    ///   <item>地理只影响 <c>delay</c>，不影响可见性（可见性由 D4 投递判定）。</item>
    /// </list>
    /// </summary>
    public sealed class DeliveryTable
    {
        private readonly Dictionary<DeliveryChannel, DeliveryChannelRule> _rules =
            new Dictionary<DeliveryChannel, DeliveryChannelRule>();

        /// <summary>
        /// 机密程度对延迟的**乘子**（ADR-0006 D3：<c>(1 + secrecySlowdown[secrecy])</c>）。
        /// 键 = secrecy 0-4。缺键 = 1.0（不减速）。
        /// </summary>
        public Dictionary<int, double> SecrecyDelayMul { get; set; } = new Dictionary<int, double>();

        /// <summary>
        /// 听众档对保真度的**乘子**（ADR-0006 D3：<c>fidelityBase[channel] × listenerDecay[听众档]</c>）。
        /// 键 = tier 0-4。缺键 = 1.0（不衰减）。
        /// </summary>
        public Dictionary<int, double> TierFidelityMul { get; set; } = new Dictionary<int, double>();

        public void Add(DeliveryChannelRule rule)
        {
            if (rule == null) throw new ArgumentNullException(nameof(rule));
            if (rule.DelayMinTicks < 0)
                throw new ArgumentOutOfRangeException(
                    nameof(rule), rule.DelayMinTicks, "投递延迟下限不得为负");
            if (rule.DelayMaxTicks < rule.DelayMinTicks)
                throw new ArgumentOutOfRangeException(
                    nameof(rule), rule.DelayMaxTicks, "投递延迟上限不得小于下限");
            if (rule.FidelityBase < 0.0 || rule.FidelityBase > 1.0)
                throw new ArgumentOutOfRangeException(
                    nameof(rule), rule.FidelityBase, "保真度基准必须落在 0-1");
            _rules[rule.Channel] = rule;
        }

        public bool Has(DeliveryChannel channel)
        {
            return _rules.ContainsKey(channel);
        }

        /// <summary>
        /// 取渠道参数。缺表 = 配置错误，**必须报错不得静默兜底**
        /// （agents/constraints.md §四.5 #7：不得静默降级）。
        /// </summary>
        public DeliveryChannelRule Get(DeliveryChannel channel)
        {
            DeliveryChannelRule rule;
            if (!_rules.TryGetValue(channel, out rule))
                throw new InvalidOperationException(
                    "投递参数表缺渠道 " + channel + " —— 请检查 data/tuning 的 delivery 段（ADR-0006 D3）");
            return rule;
        }

        public IReadOnlyCollection<DeliveryChannelRule> AllRules
        {
            get { return new List<DeliveryChannelRule>(_rules.Values).AsReadOnly(); }
        }

        public double SecrecyDelayMultiplier(int secrecy)
        {
            double v;
            return SecrecyDelayMul.TryGetValue(secrecy, out v) ? v : 1.0;
        }

        public double TierFidelityMultiplier(ListenerTier tier)
        {
            double v;
            return TierFidelityMul.TryGetValue((int)tier, out v) ? v : 1.0;
        }
    }

    /// <summary>
    /// 渠道路由策略（ADR-0006 D3：**渠道由地理与技术条件决定**）。
    ///
    /// <para>
    /// <b>为什么是接口而不是引擎内置实现</b>：渠道选择需要"城市间位置关系（<c>§二十二 v0.5 §1.4</c> 5 档表）/
    /// 电报局分布 / 通商口岸"这类**游戏层**数据，而引擎（<c>ShadowEmpire.Sim</c>）不认识具体地名
    /// （ADR-0003 D1 引擎/游戏解耦 + control-manifest §二「引擎不得出现具体势力名/人名」）。
    /// 故引擎只定义契约，由调用方注入。
    /// </para>
    ///
    /// <para>
    /// 返回 <c>null</c> = 该渠道对这条 listener 不可达（本消息不投递）。注意这与
    /// D4 的机密判定不同：D4 由 <see cref="MessageBus"/> 按 <c>tier &gt;= secrecy</c> 判定，
    /// 本接口只管"走哪条路"。
    /// </para>
    /// </summary>
    public interface IMessageRouting
    {
        /// <summary>
        /// listenerId 是 <see cref="ITarget.Id"/> 的快照（机制中立字符串）—— 路由策略
        /// 基于 string namespace 是因投递表 / 地理 / 技术条件仍是字符串关联。
        /// </summary>
        DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier);
    }
}
