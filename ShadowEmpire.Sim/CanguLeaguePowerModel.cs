using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.53.3 #32 列强多极化补丁（2026-09-23 W4-2 落地）
    ///
    /// <para>
    /// §16.4.2 苍狼内部"列强利益集团"派系层（5 派系）—— 不拆势力，保持 §16.4 七势力总数不变（v0.24 #11b）。
    /// Q10-A 拍板：5 派系 = 东陲派 / 瀚海派 / 西洋派 / 南洋派 / 内陆派
    /// （公理 8 化名独立创造，对接苍狼 7 家族：爱新氏/叶氏/关氏/佟氏/索伦氏/漠北氏/寒山氏）
    /// </para>
    ///
    /// <para>
    /// §16.4.6 集体 vs 个人 — 新增"列强利益集团"作为第 5 类派系（与中央派/地方派/民间教派/商业派并列）
    /// §15.7 势力 AI 行为目录 — 苍狼 AI 行为新增"列强利益分化"维度（每 tick 按利益集团力量对比重算）
    /// </para>
    ///
    /// <para>
    /// 反制概率公式（Q10-A 拍板锁定）：
    ///   反制概率 = 列强派系力量对比 × 0.4 + 本土压力 × 0.6
    ///   下限 = 0.3 · 上限 = 0.5
    /// 5 派制衡稳态判据（H_gp_01 主测）：
    ///   任一列强派系势力 < 50% + 列强派系间力量对比 ≥ 0.3 → 稳态
    /// </para>
    /// </summary>
    public static class CanguLeaguePowerModel
    {
        public const int FactionCount = 5;
        public const float MinCounterProbability = 0.3f;
        public const float MaxCounterProbability = 0.5f;
        public const float MaxSingleFactionRatio = 0.5f;
        public const float MinBalanceRatio = 0.3f;

        /// <summary>
        /// 列强派系枚举（Q10-A 拍板 · 公理 8 化名独立创造）。
        /// </summary>
        public enum FactionPole
        {
            /// <summary>东陲派（公理 8 化名 · 历史原型沙俄）。对接爱新氏 + 寒山氏。</summary>
            DongChui,

            /// <summary>瀚海派（公理 8 化名 · 历史原型日本）。对接叶氏 + 漠北氏。</summary>
            HanHai,

            /// <summary>西洋派（公理 8 化名 · 历史原型英国）。对接关氏。</summary>
            XiYang,

            /// <summary>南洋派（公理 8 化名 · 历史原型美国）。对接佟氏。</summary>
            NanYang,

            /// <summary>内陆派（公理 8 化名 · 历史原型法国）。对接索伦氏。</summary>
            NeiLu,
        }

        /// <summary>
        /// 列强派系枚举 → 公理 8 化名（叙事层用词）。
        /// </summary>
        public static string PoleName(FactionPole pole)
        {
            switch (pole)
            {
                case FactionPole.DongChui: return "东陲派";
                case FactionPole.HanHai:   return "瀚海派";
                case FactionPole.XiYang:   return "西洋派";
                case FactionPole.NanYang:  return "南洋派";
                case FactionPole.NeiLu:    return "内陆派";
                default: return pole.ToString();
            }
        }

        /// <summary>
        /// 苍狼内部 5 派系数（公理 8 化名 · 历史咬合）。
        /// </summary>
        public static readonly (FactionPole pole, string[] alignedFamilies)[]
            FactionToFamilies = new[]
            {
                (FactionPole.DongChui, new[] { "爱新氏", "寒山氏" }),
                (FactionPole.HanHai, new[] { "叶氏", "漠北氏" }),
                (FactionPole.XiYang, new[] { "关氏" }),
                (FactionPole.NanYang, new[] { "佟氏" }),
                (FactionPole.NeiLu, new[] { "索伦氏" }),
            };

        /// <summary>
        /// 列强派系势力公式（与 FactionPowerModel 一致，简化版）。
        ///   派系势力 = base + 经济贡献 × 0.4 + 军事贡献 × 0.3 + 外交贡献 × 0.3
        /// </summary>
        public static float FactionPower(
            float economicContribution,
            float militaryContribution,
            float diplomaticContribution,
            float baseContribution = 0f)
        {
            float p = baseContribution
                    + economicContribution * 0.4f
                    + militaryContribution * 0.3f
                    + diplomaticContribution * 0.3f;
            return Math.Max(0f, p);
        }

        /// <summary>
        /// 列强派系间力量对比（最大 - 最小 / 总和 → 0-1）。
        /// </summary>
        public static float FactionPowerRatio(float[] factionPowers)
        {
            if (factionPowers == null || factionPowers.Length == 0) return 0f;
            float max = float.MinValue, min = float.MaxValue, sum = 0f;
            foreach (var p in factionPowers)
            {
                if (p > max) max = p;
                if (p < min) min = p;
                sum += p;
            }
            if (sum <= 0f) return 0f;
            return (max - min) / sum;
        }

        /// <summary>
        /// 单派系占苍狼总势力的比例。
        /// </summary>
        public static float SingleFactionRatio(float singleFactionPower, float totalCanguPower)
        {
            if (totalCanguPower <= 0f) return 0f;
            return singleFactionPower / totalCanguPower;
        }

        /// <summary>
        /// 反制概率公式（Q10-A 拍板锁定 0.3-0.5）。
        ///   反制概率 = 列强派系力量对比 × 0.4 + 本土压力 × 0.6
        ///   下限 = 0.3 · 上限 = 0.5
        /// </summary>
        public static float CounterProbability(float powerRatio, float localPressure)
        {
            float raw = powerRatio * 0.4f + localPressure * 0.6f;
            return Math.Max(MinCounterProbability, Math.Min(raw, MaxCounterProbability));
        }

        /// <summary>
        /// §15.7 列强利益分化 AI 行为表（每 tick 按利益集团力量对比重算）。
        /// </summary>
        public enum LeagueAction
        {
            /// <summary>列强合作（力量对比 &lt; 0.3）。</summary>
            Cooperation,

            /// <summary>列强制衡（0.3 ≤ 力量对比 &lt; 0.7）。</summary>
            Balance,

            /// <summary>列强对抗（力量对比 ≥ 0.7）。</summary>
            Confrontation,

            /// <summary>列强背弃（反制概率命中）。</summary>
            Backout,
        }

        /// <summary>
        /// 苍狼 AI 行为判定（§15.7）。
        /// </summary>
        public static LeagueAction DecideAction(float powerRatio, float counterProbabilityRoll)
        {
            if (counterProbabilityRoll >= MaxCounterProbability
                && counterProbabilityRoll <= 1.0f)
            {
                // 反制概率命中（0.5 ≤ roll ≤ 1.0）→ 列强背弃
                return LeagueAction.Backout;
            }

            if (powerRatio < MinBalanceRatio) return LeagueAction.Cooperation;
            if (powerRatio < 0.7f) return LeagueAction.Balance;
            return LeagueAction.Confrontation;
        }

        /// <summary>
        /// §16.4.6 第 5 类派系（列强利益集团）— 与中央派 / 地方派 / 民间教派 / 商业派并列。
        /// </summary>
        public static readonly string[] CollectiveVsIndividualCategories = new[]
        {
            "中央派",
            "地方派",
            "民间教派",
            "商业派",
            "列强利益集团",  // v0.53.3 新增第 5 类
        };

        /// <summary>
        /// H_gp_01 主测 — 5 派制衡稳态判据。
        ///   稳态 = (任一列强派系势力 &lt; 50%) AND (列强派系间力量对比 ≥ 0.3)
        /// </summary>
        public static bool IsBalancedSteadyState(float[] factionPowers)
        {
            if (factionPowers == null || factionPowers.Length == 0) return false;
            float sum = 0f;
            foreach (var p in factionPowers) sum += p;
            if (sum <= 0f) return false;

            // 检查任一派系 < 50%
            foreach (var p in factionPowers)
            {
                if (p / sum > MaxSingleFactionRatio) return false;
            }

            // 检查力量对比 ≥ 0.3
            float ratio = FactionPowerRatio(factionPowers);
            return ratio >= MinBalanceRatio;
        }

        /// <summary>
        /// 列强利益分化总公式（§15.7 AI 修正）。
        ///   列强利益分化 = Σ(列强派系势力 × 列强利益权重) / Σ(列强派系势力)
        ///   苍狼整体政策 = base_policy + 列强利益分化修正
        ///   修正范围 = [-0.2, +0.2]
        /// </summary>
        public static float LeagueInterestDivergence(float[] factionPowers, float[] interestWeights)
        {
            if (factionPowers == null || interestWeights == null) return 0f;
            if (factionPowers.Length != interestWeights.Length) return 0f;

            float weightedSum = 0f, totalPower = 0f;
            for (int i = 0; i < factionPowers.Length; i++)
            {
                weightedSum += factionPowers[i] * interestWeights[i];
                totalPower += factionPowers[i];
            }
            if (totalPower <= 0f) return 0f;
            return weightedSum / totalPower;
        }

        /// <summary>
        /// 苍狼整体政策修正（把 [0, 1] 的利益分化映射到 [-0.2, +0.2]）。
        /// </summary>
        public static float CanguPolicyModifier(float leagueDivergence)
        {
            float clamped = Math.Max(0f, Math.Min(1f, leagueDivergence));
            return (clamped - 0.5f) * 0.4f;  // [-0.2, +0.2]
        }
    }
}
