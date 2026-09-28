namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 事件源分类（4 档 · sim 引擎核心数据形状）。
    ///
    /// <para>
    /// <b>归属</b>：本枚举是**机制维度**（"事件从哪里来"的抽象分类，
    /// 不含任何剧本内容）→ 留 sim 引擎。`EventSource` 与 ADR-0019 D4 的
    /// 目标撤回触发 <c>RetractionTrigger</c> 同款语义：分类本身不预判内容。
    /// </para>
    /// </summary>
    public enum EventSource
    {
        Player,
        ThirdParty,
        WorldAutonomy,
        SimEngineTrigger
    }

    /// <summary>
    /// 优先级（ADR-0008 D8.1 · 2026-XX 重构版）。
    ///
    /// <para>
    /// 同 tick 排序键第 2 级：<b>5 档离散，强类型</b>，不允许跨档插值。
    /// 数值固定仅供排序；调用方不得加减、不得超出枚举范围。
    /// </para>
    ///
    /// <para>
    /// 排序：<b>高者先落地</b>（Critical 在前，Minimal 在后）。
    /// Critical=100 最大，<see cref="System.Collections.Generic.Comparer{T}.Default"/>
    /// 的数值降序即同 tick 排序方向 —— 不需要额外映射表。
    /// </para>
    ///
    /// <para>
    /// <b>为什么是 5 档而不是裸 int</b>：用户 2026-XX 评审指出现有 int 字段
    /// 在测试里被填成 0 和 5、文档没规定档位，等价于"可调但不可信"。
    /// 收敛到 5 档枚举让引擎对"什么算更优先"有共同语言，
    /// 也让引擎外的自治主体（已迁出引擎）
    /// 的固定优先级评估
    /// 能直接说「Critical / High / Medium」，不需要记魔法数字。
    /// </para>
    ///
    /// <para>
    /// <b>默认档</b> = <see cref="Medium"/>（=60）。一般决议走 Medium，
    /// 高优先级必须显式标记；Minimal 不作为默认路径（防止误用）。
    /// </para>
    /// </summary>
    public enum PriorityLevel
    {
        Minimal  = 20,
        Low      = 40,
        Medium   = 60,
        High     = 80,
        Critical = 100,
    }
}