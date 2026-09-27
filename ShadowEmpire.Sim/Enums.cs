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
