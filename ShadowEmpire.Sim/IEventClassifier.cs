namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 事件原因分类接缝（**引擎侧语义 key → 落盘字符串的抽出**）。
    ///
    /// <para>
    /// <b>抽出动机</b>：<see cref="EventEngine"/> 原本在 5 处直接写死事件类型的字面量
    /// （<c>"ResolutionRecorded"</c> / <c>"PendingCancelled"</c> / <c>"Occurred:" + ev.EventType</c> /
    /// <c>"TargetChoiceRequested"</c> / <c>"ResolutionSuperseded"</c>）。
    /// 这些字符串会进 <see cref="WorldHistory"/> 的 <c>eventType</c> 字段，
    /// 游戏层若想加自己的分类标签（如「决议作废:预算未到位」
    /// 这类扩展）只能绕开 EventEngine 直接写历史,或字符串拼接拼接。
    /// </para>
    ///
    /// <para>
    /// <b>抽象边界</b>：本接缝只负责**5 个语义 key 翻译成落盘字符串**。
    /// 引擎不规定游戏层如何扩展（如「决议作废」可分多种原因）—— 那由 policy
    /// 实现的 <see cref="IEventClassifier"/> 自行决定（可通过新方法或返回带后缀的串）。
    /// </para>
    ///
    /// <para>
    /// <b>零侵入</b>：<see cref="DefaultEventClassifier"/> 与旧字面量 1:1 等价,
    /// EventEngine 不注入即用默认行为,policy 侧无须改动。
    /// </para>
    ///
    /// <para>
    /// <b>为何不暴露为开放 string → string 字典</b>：5 个语义 key 是引擎**机制**固定的
    /// 状态变迁点（"决议被记录"/"决议被取代"/"待定被撤销"等）—— 让实现者**必须**覆盖
    /// 这 5 个方法而不是塞一字典,避免出现"忘配某 key → 默认 null → 历史出错"的失误
    /// （承本项目一贯做法：让错误写法做不到）。
    /// </para>
    /// </summary>
    public interface IEventClassifier
    {
        /// <summary>决议被记录时（<c>ResolutionRecorded</c>）的落盘字符串。</summary>
        string ResolutionRecorded();

        /// <summary>待定被撤销时（<c>PendingCancelled</c>）的落盘字符串。</summary>
        string PendingCancelled();

        /// <summary>
        /// 事件落地时的落盘字符串前缀（<c>"Occurred:"</c>）。
        /// 引擎会把 <c>ev.EventType</c> 拼接到返回值的后面。
        /// </summary>
        string OccurredPrefix();

        /// <summary>目标撤回进入玩家选择时（<c>TargetChoiceRequested</c>）的落盘字符串。</summary>
        string TargetChoiceRequested();

        /// <summary>决议被新决议取代时（<c>ResolutionSuperseded</c>）的落盘字符串。</summary>
        string ResolutionSuperseded();

        /// <summary>待定超期时（<c>PendingExpired</c>）的落盘字符串。</summary>
        string PendingExpired();
    }

    /// <summary>
    /// <see cref="IEventClassifier"/> 的引擎兜底实现。
    ///
    /// <para>
    /// 与 EventEngine 2026-XX 评审前的字面量 1:1 等价,保证现存世界史存档
    /// 与回归断言（测试断言依赖 <c>"PendingCancelled"</c> /
    /// <c>"TargetChoiceRequested"</c> / <c>"ResolutionRecorded"</c>）零差异。
    /// </para>
    /// </summary>
    public sealed class DefaultEventClassifier : IEventClassifier
    {
        public string ResolutionRecorded() { return "ResolutionRecorded"; }
        public string PendingCancelled() { return "PendingCancelled"; }
        public string OccurredPrefix() { return "Occurred:"; }
        public string TargetChoiceRequested() { return "TargetChoiceRequested"; }
        public string ResolutionSuperseded() { return "ResolutionSuperseded"; }
        public string PendingExpired() { return "PendingExpired"; }
    }
}