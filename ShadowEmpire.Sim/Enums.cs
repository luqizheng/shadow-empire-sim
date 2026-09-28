namespace ShadowEmpire.Sim
{
    // ADR-0012 v0.55+: PoliticalSystem 枚举已删除（主分类迁至 AxisVector）。
    // 4 档制标签作为派生 UI 短名由 DominantAxisLabel 承担（详见 Stance.cs）。

    public enum CentralLocalStructure
    {
        Unitary,
        Federal,
        Confederation
    }

    public enum EthnicComposition
    {
        Homogeneous,
        Pluralist
    }

    public enum FactionType
    {
        Hawk,
        Dove
    }

    /// <summary>
    /// §15.4 reaction matrix（G1 stub）：反应矩阵求解已整体下沉宿主域层
    /// <c>Nirvana.Core.Domain</c>（承 ADR-0002，2026-09-27）。
    /// Full 9-class matrix scheduled for Phase 3 第 9 项后续迭代.
    /// </summary>
    public enum ImpactType
    {
        Assassination,
        Defection,
        Coup,
        SovereigntyTransfer,
        FamilyCoup,
        CentralPurge,
        ExternalPressure,
        FakeNews,
        MilitaryManeuver,
        /// <summary>
        /// v0.53.2 #31 经济半殖民（2026-09-23 W4-2 落地）
        /// 触发判据：半殖民指数 ≥ 0.5 + 持续 ≥ 3 tick + 本土控制 ≥ 50%
        /// 反应强度上限：0.7
        /// </summary>
        EconomicDependence
    }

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
    /// 也让 <see cref="AutonomousFactionAgent"/> 的固定优先级评估
    /// （Retaliate &gt; CounterScheme &gt; FormAlliance）能直接说
    /// 「Critical / High / Medium」，不需要记魔法数字。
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

    /// <summary>
    /// ⚠️ 孤儿枚举（2026-09-27 · 承 ADR-0002）：领域模块整体下沉宿主域层
    /// （<c>Nirvana.Core.Domain</c>）后，本枚举在引擎内**已无消费者**。
    /// 保留不删以免牵动 <see cref="EventSkeleton"/> 的序列化面；孤儿清理另立项。
    /// </summary>
    public enum PropagationMode
    {
        Ripple,
        Resonance,
        Chain
    }
}
