namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 主体契约（2026-XX 重构版 · ADR-0005 v0.38.x 简化）。
    ///
    /// <para>
    /// 历史：本类曾是 4 层主体契约（SimEngine / Faction / Group / Npc），
    /// 由 <see cref="AgentLayer"/> 枚举 + <see cref="IFactionAgent"/> /
    /// <see cref="IGroupAgent"/> / <see cref="INpcAgent"/> 三个子接口组成。
    /// 这些层化与子接口的"宣战 / 投票 / 暗杀"等方法
    /// **属游戏层（policy / game）的领域语义**，引擎不再预设。
    /// </para>
    ///
    /// <para>
    /// <b>2026-XX 评审后的最小集</b>：本接口只声明"引擎感知主体所需的最小面"
    /// —— <c>Id</c> 标识、<c>Catalog</c> 行为目录、<c>RngStream</c> 域流、
    /// <c>OnPerception</c> 感知入口、<c>TickIntent</c> 意图入口。
    /// 主体是什么"层"、要不要走 hawk/dove 调性、是否要管 VIP NPC、关系、
    /// 私人议程 —— 全部由调用方实现自行决定。
    /// </para>
    ///
    /// <para>
    /// <b>纪律</b>（承 agents/constraints.md §四.5 #8）：主体感知
    /// <b>只能</b>来自 <see cref="MessageBus"/> 的投递，
    /// <see cref="PerceptionEvent.Message"/> 为 null 表示"非投递来源的内部触发"。
    /// </para>
    /// </summary>
    public interface IAgent
    {
        /// <summary>主体 id（在所属注册表内唯一）。</summary>
        int Id { get; }

        /// <summary>行为目录（调用方侧实现）。引擎只观察 <c>Count</c>，不消费具体条目。</summary>
        BehaviorCatalog Catalog { get; }

        /// <summary>
        /// 主体专享的 RNG 域流（分域流，承 ADR-0001 D2）。
        /// 构造时由调用方用 <c>"agent.&lt;listenerId&gt;"</c> 命名，
        /// 同 seed → 同序列 → 同 seed 可复现。
        /// </summary>
        SimRNG RngStream { get; }

        /// <summary>感知入口（相位 1 · 投递到达时调用）。</summary>
        void OnPerception(PerceptionEvent evt);

        /// <summary>意图入口（相位 2 · tick 推进时调用）。</summary>
        void TickIntent(int tick);
    }

    /// <summary>
    /// 可选的「tick 感知」主体。
    ///
    /// <para>
    /// 实现本接口后，<see cref="PerceptionDecisionLoop"/>
    /// 会在 <c>TickIntent</c> 之前调用 <see cref="OnTick"/>。
    /// 不实现本接口的既有主体行为完全不变。
    /// </para>
    /// </summary>
    public interface ITickAwareAgent
    {
        void OnTick(int tick);
    }

    /// <summary>
    /// 行为目录（2026-XX 简化）。
    ///
    /// <para>
    /// 引擎侧只观察条目数量，不消费条目内容（具体条目属调用方实现）。
    /// 上限常量（旧版 23×3 = 69）已随 <see cref="AgentLayer"/> 删除而一并去除。
    /// </para>
    /// </summary>
    public class BehaviorCatalog
    {
        public int Count { get; private set; }
        public void Add() { Count++; }
    }

    /// <summary>
    /// 感知事件 = 一次投递抵达主体（ADR-0006 D1 + ADR-0005 D1 的接口落点）。
    ///
    /// <para>
    /// <b>2026-09-25 桥实现补字段</b>：增 <see cref="Message"/>。原形态只有
    /// <c>Tick</c> + <c>Payload</c>，主体无法区分"我收到了哪条投递副本、走什么渠道、
    /// 保真度多少"—— 而这三项正是 D3/D4 的全部内容（fidelity 还是三档置信度的来源）。
    /// </para>
    ///
    /// <para>
    /// <b>纪律</b>（agents/constraints.md §四.5 #8）：主体感知**只能**来自
    /// <see cref="MessageBus"/> 的投递。不得由调用方直接塞入全局状态。
    /// <see cref="Message"/> 为 null 表示"非投递来源的内部触发"，属例外情形，
    /// 引擎侧不得以它作为读取世界真相的入口。
    /// </para>
    /// </summary>
    public class PerceptionEvent
    {
        public int Tick { get; set; }

        /// <summary>投递内容。约定为 <see cref="OccurredEvent"/>（同一程序集内不强类型化，保留既有宽松契约）。</summary>
        public object Payload { get; set; }

        /// <summary>本次投递副本（eventId / tArrive / fidelity / channel）。null = 非投递来源。</summary>
        public Message Message { get; set; }
    }
}