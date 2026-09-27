using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.53.1 #30 派系分歧触发器（2026-09-23 W4-2 落地）
    ///
    /// <para>
    /// §15.6 链式传播新增"派系内分歧"通道（与血缘/婚姻/师生/同窗/政敌/利益/把柄/地理相邻/外交关系值并列）；
    /// §20 派系卡片新增"少壮派"维度（4 维：人数 / 立场 / 活跃度 / 领袖候选）；
    /// §16.4 家族利益 4 维（E/P/S/C）与少壮派立场对齐。
    /// </para>
    ///
    /// <para>
    /// 数学模型：分裂概率 = min(基础概率 + 事件冲击 × 派系凝聚力倒数, 30%)
    ///   - 基础概率 = 0.05
    ///   - 事件冲击 = 0.10 - 0.20（按事件类型）
    ///   - 派系凝聚力倒数 = 1 - 凝聚力（0-1）
    ///   - 上限 = 30%（保护涌现感）
    /// </para>
    /// </summary>
    public static class FactionDissension
    {
        public const float MaxSplitProbability = 0.30f;
        public const float BaseProbability = 0.05f;

        /// <summary>
        /// §20 派系卡片新增"少壮派"维度（4 维）。
        /// </summary>
        public sealed class YoungFactionDimension
        {
            /// <summary>少壮派人数（0-100）</summary>
            public int MemberCount { get; set; }

            /// <summary>少壮派立场 · 务实（0-1）</summary>
            public float StancePragmatist { get; set; }

            /// <summary>少壮派立场 · 教令（0-1）</summary>
            public float StanceDoctrine { get; set; }

            /// <summary>少壮派立场 · 武人（0-1）</summary>
            public float StanceMilitary { get; set; }

            /// <summary>少壮派立场 · 中间（0-1）</summary>
            public float StanceCenter { get; set; }

            /// <summary>活跃度（0-1）</summary>
            public float Activity { get; set; }

            /// <summary>领袖候选（人物 ID 列表，1-3 人）</summary>
            public List<string> LeaderCandidates { get; set; }
        }

        /// <summary>
        /// 派系凝聚力公式（§十五 §十五.5 派生）。
        ///   凝聚力 = 派系历史时长 × 0.3 + 派系共同经历 × 0.4 + 领袖魅力 × 0.3
        /// </summary>
        public static float Cohesion(float historyYears, float sharedExperiences, float leaderCharisma)
        {
            return historyYears * 0.3f + sharedExperiences * 0.4f + leaderCharisma * 0.3f;
        }

        /// <summary>
        /// §16.4 联动公式 — §16.4 家族利益 4 维（E/P/S/C）与少壮派立场对齐。
        ///   对齐度 = Σ(E_i × 立场_i) / (4 × max(E_i))
        ///   对齐度 ≥ 0.6 → 倾向支持中枢
        ///   对齐度 < 0.4 → 倾向分裂
        /// </summary>
        public static float Alignment(float e_E, float e_P, float e_S, float e_C,
                                      float s_Pragmatist, float s_Doctrine, float s_Military, float s_Center)
        {
            float sum = e_E * s_Pragmatist + e_P * s_Doctrine
                      + e_S * s_Military + e_C * s_Center;
            float maxE = Math.Max(Math.Max(e_E, e_P), Math.Max(e_S, e_C));
            if (maxE <= 0f) return 0f;
            return sum / (4f * maxE);
        }

        /// <summary>
        /// 派系分裂概率公式（v0.53.1 核心）。
        /// </summary>
        public static float SplitProbability(
            float eventShock,
            float cohesion)
        {
            float cohesionReciprocal = 1f - Math.Clamp(cohesion, 0f, 1f);
            float raw = BaseProbability + eventShock * cohesionReciprocal;
            return Math.Min(raw, MaxSplitProbability);
        }

        /// <summary>
        /// §20 派系卡片新增字段（§16.4 联动）— 派系生态延伸。
        ///   少壮派影响力 = 人数 × 活跃度 × 派系立场偏移度
        ///   派系分裂触发 = 少壮派影响力 > 阈值 × (1 - 派系凝聚力)
        /// </summary>
        public static float YoungFactionInfluence(
            YoungFactionDimension young,
            float stanceOffset,
            TuningParams tuning)
        {
            if (young == null || tuning == null) return 0f;
            return young.MemberCount * young.Activity * stanceOffset;
        }

        /// <summary>
        /// 派系分裂触发判定 — 返回是否触发分裂（事件 + 不满度）。
        /// 重大事件发生 + 派系内不满度 > 阈值（按派系类型差异化） + 分裂概率 roll 命中。
        /// </summary>
        public static bool ShouldTriggerSplit(
            bool majorEventOccurred,
            float internalDissatisfaction,
            float dissatisfactionThreshold,
            float splitProbabilityRoll)
        {
            if (!majorEventOccurred) return false;
            if (internalDissatisfaction <= dissatisfactionThreshold) return false;
            return splitProbabilityRoll > 0f
                && splitProbabilityRoll <= MaxSplitProbability;
        }

        /// <summary>
        /// 分裂后续行为：分裂成功 → 主流派（~70% 成员） + 少壮派（~30% 成员）。
        /// </summary>
        public static (int mainstreamCount, int youngCount) SplitMembership(int originalCount)
        {
            int mainstream = (int)(originalCount * 0.70f);
            int young = originalCount - mainstream;
            return (mainstream, young);
        }

        /// <summary>
        /// §16.4 家族立场对齐度判定（与少壮派立场对比）。
        ///   对齐度 ≥ 0.6 → 倾向支持中枢
        ///   对齐度 < 0.4 → 倾向分裂
        ///   0.4 ≤ 对齐度 < 0.6 → 中性（保持观望）
        /// </summary>
        public static FactionAlignmentStance ClassifyAlignment(float alignment)
        {
            if (alignment >= 0.6f) return FactionAlignmentStance.SupportCentral;
            if (alignment < 0.4f) return FactionAlignmentStance.ProneToSplit;
            return FactionAlignmentStance.Neutral;
        }
    }

    /// <summary>§16.4 家族立场对齐度分类（公理 3 部分可见）。</summary>
    public enum FactionAlignmentStance
    {
        /// <summary>倾向支持中枢（对齐度 ≥ 0.6）。</summary>
        SupportCentral,

        /// <summary>中性（0.4 ≤ 对齐度 < 0.6）。</summary>
        Neutral,

        /// <summary>倾向分裂（对齐度 < 0.4）。</summary>
        ProneToSplit,
    }
}
