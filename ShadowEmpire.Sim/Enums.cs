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
    /// §15.4 reaction matrix (G1 stub · 4 of 9 types implemented in ImpactResolver).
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

    public enum PropagationMode
    {
        Ripple,
        Resonance,
        Chain
    }
}
