using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// §15.2 / §15.3 派系力量模型（详见 docs/暗流涅槃/16_动态世界状态机.md）。
    ///
    /// 历史职责：
    ///   - 原有 4 个静态方法（ClampPower / DecisionTendency / W2Modulated /
    ///     TendencyLabel）在 §15.3 收口前承担"标量 clamp + 倾向判定"的最小工具。
    ///   - 2026-09-22 新增 ComputeFactionPower（FactionPowerInputs / MemberContribution）
    ///     落地 §15.3 "派系力量模型"完整合成公式，作为 §15.4 反应矩阵重算的输入契约。
    ///
    /// 公理合规：
    ///   - 公理 2（信息对称约束）：FactionPowerInputs 的所有字段都是 L0 状态层
    ///     可观测值（成员影响力 / 民意好战度 / 外部支持 / 内部分裂），不引入
    ///     隐藏"上帝参数"。
    ///   - 公理 3（看不见的行为不做）：合成公式只算"力量"，不下"行为"——
    ///     行为目录复用 §8.6，本类不进入。
    ///   - 公理 5（历史不可撤销）：FactionPowerInputs 是 in-memory POCO，
    ///     无持久化语义；持久化由 WorldState / WorldHistory 承担。
    /// </summary>
    public static class FactionPowerModel
    {
        public static float ClampPower(float raw)
        {
            return Math.Clamp(raw, 0f, 100f);
        }

        /// <summary>
        /// v0.55.5 精英三变量共振合成（公理 P3 锁 · 任一为 0 则全 0）
        /// 个人 × 利益 × 结构 = 5 维精英三变量
        /// 复用 ResonanceFormula.Resonance_i（v0.55.5 核心公式）
        /// </summary>
        public static float Resonance_i(float individual_i, float interest_i, float structure_i)
        {
            return ResonanceFormula.Resonance_i(individual_i, interest_i, structure_i);
        }

        /// <summary>
        /// v0.55.5 共振是否触发（公理 P3 锁 · 涌现感）
        /// </summary>
        public static bool IsResonating(float resonance_i)
        {
            return ResonanceFormula.IsResonating(resonance_i);
        }

        /// <summary>
        /// v0.55.6 反馈回路 30 tick 半衰期
        /// </summary>
        public static float FeedbackUpdate(float currentValue, float deltaAction, float turnsElapsed)
        {
            return ResonanceFeedbackLoop.UpdateIndividual(currentValue, deltaAction, turnsElapsed);
        }

        public static float DecisionTendency(float hawkPower, float dovePower)
        {
            return (hawkPower - dovePower) / 100f;
        }

        public static float W2Modulated(float baseW2, float decisionTendency, float modulationFactor)
        {
            return baseW2 * (1f + decisionTendency * modulationFactor);
        }

        public static string TendencyLabel(float tendency)
        {
            if (tendency > 0.15f) return "hawk";
            if (tendency < -0.15f) return "dove";
            return "swing";
        }

        // ========== §15.3 派系力量模型 · 合成公式 (2026-09-22 落地) ==========
        //
        // P(派系) = clamp( Σ 成员影响力 + 民意共振 + 外部支持 - 内部分裂 , 0, 100 )
        //
        //   成员影响力_i = 职位权重 × (个人声望 / 100) × 关系网度中心性^(1/2)
        //     职位权重: 领袖 3.0 / 军权者 2.0 / 协会要员 1.5 / 幕僚 0.8   [PLACEHOLDER·R5]
        //
        //   民意共振:
        //     主战派: +好战度 × 0.4
        //     主和派: +(100 - 好战度) × 0.4                              [PLACEHOLDER·R5]
        //
        //   外部支持 = Σ(他国暗援 + 同盟背书)                              // §5.7 接入
        //   内部分裂 = Σ(成员之间的政敌关系强度)                            // 附录 A 政敌边
        //
        // 数值精度：全部 float（与 ClampPower / 现有 sim 库一致），使用 MathF.Sqrt。
        // 边界：所有中间累加不分项 clamp；最终一次性 clamp 到 [0, 100]，与 §15.3 公式一致
        //      （这是公式自身定义的 clamp，不是"溢出静默吞掉"）。
        // 调用方契约：
        //   * inputs 列表字段若为 null 视作空（不抛异常，符合公理 2"残缺输入仍可计算"）；
        //   * 但**单项数值越界必须抛 ArgumentOutOfRangeException**
        //     （control-manifest §九 #7：数值过 100% 不得静默 clamp）。

        /// <summary>
        /// §15.3 派系力量合成计算。
        ///
        /// 输入全为 L0 可观测字段（成员贡献 / 民意好战度 / 外部支持 / 内部分裂）；
        /// 输出为 [0, 100] 的派系力量值。
        /// 不下任何"行为"——行为目录复用 §8.6，本类只回答"力量是多少"。
        /// </summary>
        /// <param name="inputs">派系力量的输入契约（POCO，in-memory）。</param>
        /// <returns>[0, 100] 区间的派系力量值。</returns>
        public static float ComputeFactionPower(FactionPowerInputs inputs)
        {
            return ComputeDetailed(inputs).Clamped;
        }

        /// <summary>
        /// §15.3 派系力量合成计算（带分项拆解 · R5-C S-1 服务端"净 Δ 输出"用）。
        ///
        /// <para>
        /// 拆解结果是**过程透明（UI 可显示分项）但不泄公式**的载体——
        /// 服务端可选择只回 delta，不回落 <paramref name="inputs"/> 的系数。
        /// </para>
        /// </summary>
        /// <param name="inputs">派系力量的输入契约（POCO，in-memory）。</param>
        /// <returns>分项 + 未截断原值 + [0,100] 截断值。</returns>
        public static FactionPowerBreakdown ComputeDetailed(FactionPowerInputs inputs)
        {
            if (inputs == null)
                return new FactionPowerBreakdown(0f, 0f, 0f, 0f, 0f, 0f);

            // —— 1) 成员影响力 Σ ——
            float memberSum = 0f;
            if (inputs.MemberContributions != null)
            {
                for (int i = 0; i < inputs.MemberContributions.Count; i++)
                {
                    var m = inputs.MemberContributions[i];
                    if (m == null) continue;
                    if (m.PositionWeight < 0f)
                        throw new ArgumentOutOfRangeException(nameof(inputs),
                            $"MemberContribution.PositionWeight 不得为负：{m.PositionWeight}");
                    if (m.Prestige < 0f || m.Prestige > 100f)
                        throw new ArgumentOutOfRangeException(nameof(inputs),
                            $"MemberContribution.Prestige 必须落在 [0, 100]：{m.Prestige}");
                    if (m.Centrality < 0f)
                        throw new ArgumentOutOfRangeException(nameof(inputs),
                            $"MemberContribution.Centrality 不得为负：{m.Centrality}");
                    float centralitySqrt = MathF.Sqrt(m.Centrality);
                    float prestige01 = m.Prestige / 100f;
                    memberSum += m.PositionWeight * prestige01 * centralitySqrt;
                }
            }

            // —— 2) 民意共振 ——
            //   主战派: +好战度 × 0.4
            //   主和派: +(100 - 好战度) × 0.4
            // 系数 0.4 由 PublicOpinionCoef 注入（§15.3 待校准值 · 数值权威在 tuning JSON）。
            // 两侧均为正向（共振即"加分"，与 §15.3 公式严格一致）。
            float warSupport = inputs.PublicWarSupport;
            if (warSupport < 0f || warSupport > 100f)
                throw new ArgumentOutOfRangeException(nameof(inputs),
                    $"FactionPowerInputs.PublicWarSupport 必须落在 [0, 100]：{warSupport}");
            float resonance = inputs.IsHawk
                ? warSupport * inputs.PublicOpinionCoef
                : (100f - warSupport) * inputs.PublicOpinionCoef;

            // —— 3) 外部支持 Σ ——
            float externalSum = SumOf(inputs.ExternalSupports);

            // —— 4) 内部分裂 Σ ——
            float internalSplitSum = SumOf(inputs.InternalSplits);

            // —— 5) 合成 + clamp ——
            float raw = memberSum + resonance + externalSum - internalSplitSum;
            return new FactionPowerBreakdown(
                memberSum, resonance, externalSum, internalSplitSum, raw, Math.Clamp(raw, 0f, 100f));
        }

        private static float SumOf(List<float> values)
        {
            if (values == null) return 0f;
            float sum = 0f;
            for (int i = 0; i < values.Count; i++) sum += values[i];
            return sum;
        }

        /// <summary>
        /// §15.3 职位权重表（领袖 3.0 / 军权者 2.0 / 协会要员 1.5 / 外围联络 1.0 / 幕僚 0.8 ·
        /// [PLACEHOLDER·R5]）。
        /// 数值由 <see cref="TuningParams"/> 注入（ADR-0002 D1 · R-06 死参数转 LIVE）。
        ///
        /// <para>
        /// <see cref="FactionPosition.Liaison"/>（外围联络 · 1.0）是 2026-09-27 补入的第 5 档：
        /// #34 R1 的干部层职位表与 #36 F2 的候选池 `authority` 都用到它，此前只存在于设计文档
        /// （faction-ledger R2 / succession-vacuum F2）。
        /// </para>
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

        /// <summary>
        /// 便捷装配：用职位字符串 + 声望 + 中心性构造一个成员贡献项。
        /// 供服务端 API（GM/UI 传入派系名册）使用，避免调用方自己算权重。
        /// </summary>
        public static MemberContribution Member(
            FactionPosition position, float prestige, float centrality, TuningParams tuning)
        {
            return new MemberContribution
            {
                PositionWeight = PositionWeight(position, tuning),
                Prestige = prestige,
                Centrality = centrality,
            };
        }
    }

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
    /// §15.3 派系力量的分项拆解（R5-C S-1 · 服务端"净 Δ / 分项"输出载体）。
    /// 纯数据，不持久化（公理 5：历史由 WorldHistory 承担）。
    /// </summary>
    public struct FactionPowerBreakdown
    {
        /// <summary>Σ 成员影响力。</summary>
        public float MemberSum;

        /// <summary>民意共振项。</summary>
        public float Resonance;

        /// <summary>Σ 外部支持。</summary>
        public float ExternalSupport;

        /// <summary>Σ 内部分裂（合成时作减项）。</summary>
        public float InternalSplit;

        /// <summary>合成原值（未截断）。</summary>
        public float Raw;

        /// <summary>最终 [0, 100] 值。</summary>
        public float Clamped;

        public FactionPowerBreakdown(
            float memberSum, float resonance, float externalSupport,
            float internalSplit, float raw, float clamped)
        {
            MemberSum = memberSum;
            Resonance = resonance;
            ExternalSupport = externalSupport;
            InternalSplit = internalSplit;
            Raw = raw;
            Clamped = clamped;
        }
    }

    /// <summary>
    /// §15.3 派系力量模型的输入契约（POCO，in-memory）。
    ///
    /// 字段全部为 L0 状态层可观测值（公理 2：信息对称约束）。
    /// 不写 JSON、不持久化（公理 5：历史不可撤销由 WorldHistory 承担）。
    /// 列表字段允许 null（视作空），调用方契约见 <see cref="FactionPowerModel.ComputeFactionPower"/>。
    /// </summary>
    public sealed class FactionPowerInputs
    {
        /// <summary>
        /// 派系成员的影响力输入。空 / null 视作无成员。
        /// </summary>
        public List<MemberContribution> MemberContributions { get; set; }

        /// <summary>
        /// true = 主战派（共振方向 = 好战度），false = 主和派（共振方向 = 100-好战度）。
        /// </summary>
        public bool IsHawk { get; set; }

        /// <summary>
        /// 民意好战度（0-100）。超出范围在合成时 clamp 到 [0, 100]。
        /// </summary>
        public float PublicWarSupport { get; set; }

        /// <summary>
        /// 民意共振系数（§15.3 = 0.4 · [PLACEHOLDER·R5]）。
        /// 由调用方从 <see cref="TuningParams.PublicOpinionCoef"/> 注入——公式不写死数值（公理 1）。
        /// </summary>
        public float PublicOpinionCoef { get; set; } = 0.4f;

        /// <summary>
        /// 外部支持多源列表（他国暗援 + 同盟背书）。每项直接相加；负值即扣减。
        /// </summary>
        public List<float> ExternalSupports { get; set; }

        /// <summary>
        /// 内部分裂多源列表（成员之间政敌关系强度）。每项直接相加；与外部支持不同，
        /// 该项在合成公式中以"减项"参与（Σ … - 内部分裂）。
        /// </summary>
        public List<float> InternalSplits { get; set; }
    }

    /// <summary>
    /// 单成员的合成输入。
    /// 公式：影响力_i = PositionWeight × (Prestige / 100) × √Centrality。
    /// </summary>
    public sealed class MemberContribution
    {
        /// <summary>职位权重（领袖 3.0 / 军权者 2.0 / 协会要员 1.5 / 幕僚 0.8 · [PLACEHOLDER·R5]）。</summary>
        public float PositionWeight { get; set; }

        /// <summary>个人声望（0-100）。</summary>
        public float Prestige { get; set; }

        /// <summary>关系网度中心性（≥ 0；sqrt 输入项）。</summary>
        public float Centrality { get; set; }
    }
}
