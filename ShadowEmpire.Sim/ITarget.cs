namespace ShadowEmpire.Sim
{
    /// <summary>
    /// **可影响世界的主体**（2026-XX 抽象清理版 · 机制中立契约）。
    ///
    /// <para>
    /// <b>核心抽象</b>：引擎对"目标 / 主体 / 发起人"的所有引用都收敛为这一个接口。
    /// 契约只要求 <see cref="Id"/> 字符串 —— 引擎不识别 NPC / 集团 / 国家 / 城市等
    /// 任何具体分类，那都是宿主层 GameRule 概念。
    /// </para>
    ///
    /// <para>
    /// <b>统一前</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><c>SubjectRef</c>（发起人）+ <c>TargetRef</c>（目标）+ <c>ListenerRegistration.ListenerId</c>（听众）—— 三套独立机制</item>
    ///   <item>都带 <c>RefKind</c> 枚举（Player/Faction/Npc/City/SimEngine/Group）</item>
    ///   <item><c>TargetRef</c> 还带 <c>TargetRole</c>（Primary/Bystander/...）+ Weight + 复合目标（SecondaryId/Kind）</item>
    /// </list>
    ///
    /// <para>
    /// <b>统一后</b>：以上全部删除。三者统一为 <c>ITarget</c>：
    /// </para>
    /// <list type="bullet">
    ///   <item><c>Resolution.Initiator : ITarget</c></item>
    ///   <item><c>Resolution/PendingOccurrence/OccurredEvent.Targets : List&lt;ITarget&gt;</c></item>
    ///   <item><c>ListenerRegistration.Listener : ITarget</c></item>
    /// </list>
    ///
    /// <para>
    /// <b>引擎用 ITarget 干什么</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><see cref="ITargetStateProvider.EvaluateTarget"/> —— 拿 Id 问宿主"这目标还有效吗?"</item>
    ///   <item><see cref="IInitiatorClassifier.Classify"/> —— 拿 Id 决定 EventSource</item>
    ///   <item><c>ListenerRegistration</c> 投递匹配 —— 拿 Id 比对 listener</item>
    ///   <item><see cref="IImpactResolver.ApplyImpact"/> —— 拿 Id + 宿主 ITarget 实例,做数值核算</item>
    /// </list>
    ///
    /// <para>
    /// <b>下沉到宿主的件</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><b>RefKind</b>（Faction/Group/Npc/City/...）—— 引擎不再有枚举;宿主管自己</item>
    ///   <item><b>TargetRole</b>（Primary/Bystander/...）—— 引擎不再区分;所有 target 都进入撤回判定路径</item>
    ///   <item><b>Weight</b>（多目标分配）—— 引擎从未读取,纯历史包袱,删除</item>
    ///   <item><b>复合目标</b>（SecondaryId/Kind + IsComposite）—— 下沉:宿主要表达"A ↔ B 关系"用多个 ITarget</item>
    /// </list>
    /// </summary>
    public interface ITarget
    {
        /// <summary>机制中立的全局唯一 id（命名空间由宿主约定）。</summary>
        string Id { get; }
    }
}