namespace ShadowEmpire.Sim
{
    /// <summary>
    /// sim 引擎侧**最小承载类型** · 势力状态的接缝桩（2026-XX 评审新增）。
    ///
    /// <para>
    /// <b>历史</b>：原 sim 引擎持有完整 <c>NationState</c>（含 NPC 立场 / MedianStance /
    /// Dominion 派生等 14+ 字段）。2026-XX 评审把完整 <c>NationState</c> 判定为
    /// game-rule 类型、迁出到 policy 项目 <c>Nirvana.Core/Domain/NationState.cs</c>。
    /// </para>
    ///
    /// <para>
    /// <b>本类的作用</b>：<see cref="WorldState.Nations"/> 字典的 value 现在是
    /// <c>object</c>，但 sim 仓的 <c>ImpactResolverSeamTests</c> 还需要构造一份
    /// 含 <c>FactionHawkPower</c> / <c>FactionDovePower</c> 等字段的对象通过
    /// <see cref="WorldStateReader"/> 的反射读取。<b>本类不参与游戏规则</b>，
    /// 仅承载测试所需的字段读面。完整的 game-rule 字段（NPC 立场 / MedianStance
    /// / SemiColonialIndex 等）只在 policy 端 <c>NationState</c> 里。
    /// </para>
    ///
    /// <para>
    /// <b>未来</b>：本类应被 <c>IImpactResolver</c> 的回调接口替代 —— policy 端
    /// 实现负责提供字段读取，sim 仓不再持有承载类型。当前保留是因为接缝改造
    /// 工作量超过本轮评审范围。
    /// </para>
    /// </summary>
    public class NationState
    {
        public string Name { get; set; }
        public float MinPopSensitivity { get; set; }
        public float FactionHawkPower { get; set; }
        public float FactionDovePower { get; set; }
        public float PublicWarSupport { get; set; }
        public float FearLevel { get; set; }
        public float Stability { get; set; }
        public float VacHawkSide { get; set; }
        public float VacDoveSide { get; set; }
        public float TotalForces { get; set; }
        public float SupplyBurden { get; set; }
        public float Debt { get; set; }
        public float ThreatPerception { get; set; }
        public float PlayerCredibility { get; set; }
        public float DecisionTendency => (FactionHawkPower - FactionDovePower) / 100f;
    }
}