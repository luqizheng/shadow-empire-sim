using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.53.2 #31 经济半殖民机制（2026-09-23 W4-2 落地）
    ///
    /// <para>
    /// §8.5 半殖民指数公式（Q9-A 拍板）：
    ///   半殖民指数 = 0.3 × 关税不自主度 + 0.3 × 租界面积 + 0.2 × 洋行密度 + 0.2 × 外资渗透率
    ///   上限 = 0.8（仍有 20% 自主空间 · Q9-A 拍板锁定）
    /// </para>
    ///
    /// <para>
    /// §15.4 新增冲击类型 economic_dependence — 半殖民指数 ≥ 0.5 + 持续 ≥ 3 tick + 本土控制 ≥ 50% 时触发。
    /// 反应强度 = min(0.7, 半殖民指数 × 0.8 + 外资渗透率 × 0.2)
    /// </para>
    ///
    /// <para>
    /// §16.4.2 买办家族标记（东海 / 苍狼各 3-5 个家族）· 与洋行联动公式。
    /// 公理 8 化名边界：机制层用"关税/租界/洋行/外资渗透率"；叙事层用"税关/商埠/洋商/外商把持"。
    /// </para>
    /// </summary>
    public static class SemiColonialIndex
    {
        public const float MaxIndex = 0.8f;
        public const float TriggerThreshold = 0.5f;
        public const int MinSustainedTicks = 3;
        public const float MaxReactionStrength = 0.7f;

        /// <summary>
        /// 半殖民指数公式（Q9-A 拍板 · 4 维加权）。
        ///   半殖民指数 = 0.3 × 关税不自主度 + 0.3 × 租界面积 + 0.2 × 洋行密度 + 0.2 × 外资渗透率
        /// </summary>
        public static float Compute(
            float tariffAutonomyLoss,    // 关税不自主度 (0-1)
            float concessionArea,        // 租界面积 (0-1)
            float foreignFirmDensity,    // 洋行密度 (0-1)
            float foreignCapitalRatio)   // 外资渗透率 (0-1)
        {
            float raw = 0.3f * tariffAutonomyLoss
                      + 0.3f * concessionArea
                      + 0.2f * foreignFirmDensity
                      + 0.2f * foreignCapitalRatio;
            return Math.Min(raw, MaxIndex);
        }

        /// <summary>
        /// §15.4 economic_dependence 触发判据。
        ///   半殖民指数 ≥ 0.5 + 持续 ≥ 3 tick + 本土控制 ≥ 50%
        /// </summary>
        public static bool ShouldTriggerEconomicDependence(
            float semiColonialIndex,
            int sustainedTicks,
            float localControlRatio)
        {
            return semiColonialIndex >= TriggerThreshold
                && sustainedTicks >= MinSustainedTicks
                && localControlRatio >= 0.5f;
        }

        /// <summary>
        /// 经济依赖反应强度公式。
        ///   反应强度 = min(0.7, 半殖民指数 × 0.8 + 外资渗透率 × 0.2)
        /// </summary>
        public static float ReactionStrength(float semiColonialIndex, float foreignCapitalRatio)
        {
            float raw = semiColonialIndex * 0.8f + foreignCapitalRatio * 0.2f;
            return Math.Min(raw, MaxReactionStrength);
        }

        /// <summary>
        /// §8.5 关税收入公式 — 关税收入 = 基础税 × (1 - 外资渗透率)。
        /// </summary>
        public static float TariffRevenue(float baseTariff, float foreignCapitalRatio)
        {
            float effectiveRatio = Math.Min(foreignCapitalRatio, MaxIndex);
            return baseTariff * (1f - effectiveRatio);
        }

        /// <summary>
        /// 半殖民家族分布（§16.4.2 · Q4-A 拍板）。
        ///   东海 3-5 个家族 + 苍狼 3-5 个家族 + 其他势力 0-2 个 = 6-10 个总
        /// </summary>
        public static readonly (string faction, int minCount, int maxCount, string[] candidates)[]
            BuyingFamilyDistribution = new[]
            {
                ("东海", 3, 5, new[] { "黄氏", "林氏", "周氏", "陈氏", "蔡氏" }),
                ("苍狼", 3, 5, new[] { "爱新氏", "关氏", "佟氏", "索伦氏", "漠北氏" }),
                ("其他势力", 0, 2, new[] { "" }),
            };

        /// <summary>
        /// 买办家族判定（与洋行联动公式）。
        ///   买办家族影响力 = 买办倾向 × 外在合力（与 §16.4.2 经济利益联动）
        ///   洋行密度变化 = Σ(买办家族影响力) / 城市数量
        /// </summary>
        public static float CompradorFamilyInfluence(float compradorTendency, float externalForce)
        {
            return Math.Max(0f, Math.Min(1f, compradorTendency)) * Math.Max(0f, externalForce);
        }

        /// <summary>
        /// 公理 8 化名边界 — 叙事层用词（不进入机制层）。
        /// </summary>
        public static class NarrativeAlias
        {
            public const string Tariff = "税关";
            public const string Concession = "商埠";
            public const string ForeignFirm = "洋商";
            public const string ForeignCapital = "外商把持";
        }
    }
}
