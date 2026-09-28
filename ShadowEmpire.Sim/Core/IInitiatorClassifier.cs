using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 发起人归并接缝（**引擎侧政治角色归并维度的抽出**）。
    ///
    /// <para>
    /// <b>抽出动机</b>：<see cref="EventEngine"/> 原把
    /// <c>SubjectRef</c> 的 6 档 <c>RefKind</c>（Faction / Group / Npc / City / SimEngine / Player）
    /// 归并到 4 档 <see cref="EventSource"/>（Player / ThirdParty / WorldAutonomy / SimEngineTrigger）。
    /// 这条归并逻辑严格说属**政治角色判定** —— 引擎不该替游戏决定
    /// "哪个 RefKind 算玩家 / 哪个算世界自治"。
    /// </para>
    ///
    /// <para>
    /// <b>2026-XX 抽象清理</b>：参数从 <c>SubjectRef</c> 改为 <see cref="ITarget"/>。
    /// <c>RefKind</c> 整枚举已从 sim 引擎删除 —— 归并维度完全交给调用方。
    /// </para>
    ///
    /// <para>
    /// <b>抽象边界</b>：归并维度完全交给调用方。引擎只要求接口返回非空
    /// <see cref="EventSource"/>，具体怎么归并由调用方决定
    /// （如某个游戏可能想把 Npc 单列一档 = 5 档）。
    /// </para>
    ///
    /// <para>
    /// <b>零侵入</b>：<see cref="DefaultInitiatorClassifier"/> 与旧私有方法 1:1 等价
    /// （Player → Player；其余 RefKind → WorldAutonomy；null → SimEngineTrigger）。
    /// EventEngine 不注入即用默认行为，policy 侧无须改动。
    /// </para>
    /// </summary>
    public interface IInitiatorClassifier
    {
        /// <summary>
        /// 把发起人引用归并到一个 <see cref="EventSource"/>。
        /// null 发起主体 = 系统引擎触发（默认 = SimEngineTrigger）。
        /// </summary>
        EventSource Classify(ITarget initiator);
    }

    /// <summary>
    /// <see cref="IInitiatorClassifier"/> 的引擎兜底实现。
    ///
    /// <para>
    /// 与 EventEngine 2026-XX 评审前的私有方法 <c>SourceFromInitiator</c>
    /// **字节级等价**：
    /// </para>
    /// <list type="bullet">
    ///   <item><c>null</c> → <see cref="EventSource.SimEngineTrigger"/></item>
    ///   <item><c>initiator.Id == "player"</c> → <see cref="EventSource.Player"/>（机制中立字符串约定，调用方可重定义）</item>
    ///   <item>其余 → <see cref="EventSource.WorldAutonomy"/></item>
    /// </list>
    ///
    /// <para>
    /// <b>⚠️ 默认实现的"player"判定是机制中立的字符串约定</b> —— 引擎不识别 Player 这个概念。
    /// 调用方实现可以基于自己的命名空间决定"哪个 Id 算 Player"。
    /// </para>
    /// </summary>
    public sealed class DefaultInitiatorClassifier : IInitiatorClassifier
    {
        public EventSource Classify(ITarget initiator)
        {
            if (initiator == null) return EventSource.SimEngineTrigger;
            // 2026-XX 抽象清理：原判定 "initiator.Kind == RefKind.Player" → "initiator.Id == PlayerListenerId"。
            // Player 命名空间由调用方约定,默认用 "player"（承 SimRuntime.PlayerListenerId）。
            if (string.Equals(initiator.Id, "player", StringComparison.Ordinal))
                return EventSource.Player;
            return EventSource.WorldAutonomy;
        }
    }
}