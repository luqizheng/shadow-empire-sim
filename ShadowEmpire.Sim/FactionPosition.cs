using System;

namespace ShadowEmpire.Sim
{
    /// <summary>§15.3 职位权重档（决策权重的五个档位）。</summary>
    public enum FactionPosition
    {
        /// <summary>领袖（权重 3.0）。#34 / #36 的「权力位」。</summary>
        Leader = 0,

        /// <summary>军权者（权重 2.0）。打手头子。</summary>
        MilitaryLeader = 1,

        /// <summary>协会要员（权重 1.5）。财务 / 联络。</summary>
        AssociationMember = 2,

        /// <summary>幕僚（权重 0.8）。军师。</summary>
        Staff = 3,

        /// <summary>
        /// 外围联络（权重 1.0）。2026-09-27 补入（#34 R1 干部层职位表 / #36 F2 的
        /// `position_weight` 表）；追加在末尾，不改变既有成员的值。
        /// </summary>
        Liaison = 4,

        /// <summary>
        /// 已让位（#36 R2b：权力真空期退位的老大占此值）。**不参与 P 合成**（权重 0），
        /// 也不计入 `leaders_alive`；前老大在定鼎前回归时复原为 <see cref="Leader"/>。
        /// </summary>
        Vacated = 5,
    }

    /// <summary>
    /// §15.3 职位权重档 → 数值的映射（值由 <see cref="TuningParams"/> 注入 ·
    /// [PLACEHOLDER·R5]）。逻辑与数值**逐字**取自 <c>FactionPowerModel.PositionWeight</c>。
    ///
    /// <para>
    /// 该映射是**引擎侧机制**：#34 名册的靶标边排序、#36 继位的候选 <c>authority</c>
    /// 合成均直接依赖它（被保留集引用的类型/成员按 SubTask 1.2 判据留引擎）。
    /// 领域合成公式 <c>FactionPowerModel</c> 已迁往宿主域层 <c>Nirvana.Core.Domain</c>。
    /// </para>
    /// </summary>
    public static class FactionPositionWeights
    {
        /// <summary>
        /// §15.3 职位权重表（领袖 3.0 / 军权者 2.0 / 协会要员 1.5 / 外围联络 1.0 / 幕僚 0.8）。
        /// </summary>
        public static float PositionWeight(FactionPosition position, TuningParams tuning)
        {
            if (tuning == null) throw new ArgumentNullException(nameof(tuning));
            return position switch
            {
                FactionPosition.Leader => tuning.PosWeight_Leader,
                FactionPosition.MilitaryLeader => tuning.PosWeight_MilitaryLeader,
                FactionPosition.AssociationMember => tuning.PosWeight_AssociationMember,
                FactionPosition.Liaison => tuning.PosWeight_Liaison,
                FactionPosition.Staff => tuning.PosWeight_Staff,
                // 已让位的老大不参与 P 合成（#36 R2b：退位即让出槽位，不再是权力位）
                FactionPosition.Vacated => 0f,
                _ => throw new ArgumentOutOfRangeException(nameof(position)),
            };
        }
    }
}