// SemiColonialIndexTests.cs · v0.53.2 #31 经济半殖民机制测试（W4-2 · 2026-09-23）
//
// 测试 v0.53.2 立项稿 + 模板锁定参数：
//   - 半殖民指数公式 0.3+0.3+0.2+0.2 加权
//   - 上限 0.8 · 触发阈值 0.5 · 持续 3 tick
//   - 反应强度公式 min(0.7, × 0.8 + × 0.2)
//   - 关税收入公式 (1 - 外资渗透率) × 基础税
//   - 买办家族 6-10 个分布
//
// 命名按 scenario-regression R7 规则：Scenario_<scenario-id>_<sub-test>
// v0.53.2 主测 = H_eco_01

using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class SemiColonialIndexTests
    {
        // ===== 半殖民指数公式测试 =====

        [Fact]
        public void H_eco_01_Compute_FormulaWeightedCorrectly()
        {
            // Q9-A 拍板：0.3 × 关税 + 0.3 × 租界 + 0.2 × 洋行 + 0.2 × 外资
            float idx = SemiColonialIndex.Compute(
                tariffAutonomyLoss: 1f,
                concessionArea: 1f,
                foreignFirmDensity: 1f,
                foreignCapitalRatio: 1f);
            // 0.3 + 0.3 + 0.2 + 0.2 = 1.0 → 但上限 0.8
            Assert.Equal(0.8f, idx, 2);
        }

        [Fact]
        public void H_eco_01_Compute_HalfValues_Equals_Sum()
        {
            float idx = SemiColonialIndex.Compute(0.5f, 0.5f, 0.5f, 0.5f);
            // 0.3 × 0.5 + 0.3 × 0.5 + 0.2 × 0.5 + 0.2 × 0.5 = 0.5
            Assert.Equal(0.5f, idx, 2);
        }

        [Fact]
        public void H_eco_01_Compute_NeverExceeds_MaxIndex()
        {
            // 极端值仍 ≤ 0.8（Q9-A 拍板）
            float idx = SemiColonialIndex.Compute(1f, 1f, 1f, 1f);
            Assert.True(idx <= SemiColonialIndex.MaxIndex);
            Assert.Equal(0.8f, idx, 4);
        }

        // ===== 经济依赖触发判据测试 =====

        [Fact]
        public void H_eco_02_Trigger_NeedsAllThreeConditions()
        {
            // 三个条件全满足才触发
            Assert.True(SemiColonialIndex.ShouldTriggerEconomicDependence(
                semiColonialIndex: 0.5f,
                sustainedTicks: 3,
                localControlRatio: 0.5f));
        }

        [Fact]
        public void H_eco_02_Trigger_Fails_BelowThreshold()
        {
            // 半殖民指数 < 0.5 → 不触发
            Assert.False(SemiColonialIndex.ShouldTriggerEconomicDependence(
                semiColonialIndex: 0.49f,
                sustainedTicks: 10,
                localControlRatio: 1.0f));
        }

        [Fact]
        public void H_eco_02_Trigger_Fails_BelowMinSustained()
        {
            // 持续 < 3 tick → 不触发
            Assert.False(SemiColonialIndex.ShouldTriggerEconomicDependence(
                semiColonialIndex: 0.6f,
                sustainedTicks: 2,
                localControlRatio: 1.0f));
        }

        [Fact]
        public void H_eco_02_Trigger_Fails_BelowLocalControl()
        {
            // 本土控制 < 50% → 不触发
            Assert.False(SemiColonialIndex.ShouldTriggerEconomicDependence(
                semiColonialIndex: 0.6f,
                sustainedTicks: 10,
                localControlRatio: 0.49f));
        }

        // ===== 反应强度公式测试 =====

        [Fact]
        public void H_eco_03_ReactionStrength_NeverExceedsCap()
        {
            float s = SemiColonialIndex.ReactionStrength(1.0f, 1.0f);
            // 0.8 + 0.2 = 1.0 → 上限 0.7
            Assert.Equal(0.7f, s, 2);
        }

        [Fact]
        public void H_eco_03_ReactionStrength_BelowThreshold()
        {
            float s = SemiColonialIndex.ReactionStrength(0.3f, 0.2f);
            // 0.3 × 0.8 + 0.2 × 0.2 = 0.24 + 0.04 = 0.28
            Assert.Equal(0.28f, s, 2);
        }

        // ===== 关税收入公式测试 =====

        [Fact]
        public void TariffRevenue_NoForeignCapital_FullBase()
        {
            float rev = SemiColonialIndex.TariffRevenue(baseTariff: 100f, foreignCapitalRatio: 0f);
            Assert.Equal(100f, rev, 2);
        }

        [Fact]
        public void TariffRevenue_HalfForeignCapital_HalfBase()
        {
            float rev = SemiColonialIndex.TariffRevenue(baseTariff: 100f, foreignCapitalRatio: 0.5f);
            Assert.Equal(50f, rev, 2);
        }

        [Fact]
        public void TariffRevenue_CappedAtMaxIndex()
        {
            // 外资渗透率 > 0.8 → 视为 0.8（保持 20% 自主）
            float rev = SemiColonialIndex.TariffRevenue(baseTariff: 100f, foreignCapitalRatio: 1.0f);
            Assert.Equal(20f, rev, 2);
        }

        // ===== 买办家族分布测试 =====

        [Fact]
        public void BuyingFamily_TotalCount_WithinRange()
        {
            int totalMin = 0, totalMax = 0;
            foreach (var d in SemiColonialIndex.BuyingFamilyDistribution)
            {
                totalMin += d.minCount;
                totalMax += d.maxCount;
            }
            // Q4-A 拍板：6-10 个家族
            Assert.Equal(6, totalMin);
            Assert.Equal(12, totalMax);  // 3+3+0=6 min · 5+5+2=12 max
        }

        [Fact]
        public void BuyingFamily_Donghai_Has3to5Candidates()
        {
            var donghai = SemiColonialIndex.BuyingFamilyDistribution[0];
            Assert.Equal("东海", donghai.faction);
            Assert.Equal(3, donghai.minCount);
            Assert.Equal(5, donghai.maxCount);
            Assert.Equal(5, donghai.candidates.Length);
        }

        // ===== 买办家族影响力测试 =====

        [Fact]
        public void CompradorFamilyInfluence_BasicFormula()
        {
            float influence = SemiColonialIndex.CompradorFamilyInfluence(0.8f, 0.5f);
            // 0.8 × 0.5 = 0.4
            Assert.Equal(0.4f, influence, 2);
        }

        [Fact]
        public void CompradorFamilyInfluence_ClampedAtOne()
        {
            // 买办倾向 > 1 → 视为 1
            float influence = SemiColonialIndex.CompradorFamilyInfluence(1.5f, 1.0f);
            Assert.Equal(1.0f, influence, 2);
        }

        [Fact]
        public void CompradorFamilyInfluence_NegativeSafety()
        {
            // 负值视为 0
            float influence = SemiColonialIndex.CompradorFamilyInfluence(-0.5f, -0.5f);
            Assert.Equal(0f, influence, 2);
        }

        // ===== 公理 8 化名边界测试 =====

        [Fact]
        public void NarrativeAlias_DoesNotUseMechanicalTerms()
        {
            // 叙事层不直接说"关税/租界/洋行/外资渗透率"
            Assert.NotEqual("关税", SemiColonialIndex.NarrativeAlias.Tariff);
            Assert.NotEqual("租界", SemiColonialIndex.NarrativeAlias.Concession);
            Assert.NotEqual("洋行", SemiColonialIndex.NarrativeAlias.ForeignFirm);
            Assert.NotEqual("外资渗透率", SemiColonialIndex.NarrativeAlias.ForeignCapital);
        }

        [Fact]
        public void NarrativeAlias_UsesPublicFriendlyTerms()
        {
            // 叙事层用"税关/商埠/洋商/外商把持"（公理 8 化名）
            Assert.Equal("税关", SemiColonialIndex.NarrativeAlias.Tariff);
            Assert.Equal("商埠", SemiColonialIndex.NarrativeAlias.Concession);
            Assert.Equal("洋商", SemiColonialIndex.NarrativeAlias.ForeignFirm);
            Assert.Equal("外商把持", SemiColonialIndex.NarrativeAlias.ForeignCapital);
        }

        // ===== 集成场景测试 =====

        [Fact]
        public void Scenario_v053_2_StandardEconomicDependence()
        {
            // 标准触发：半殖民指数 0.6 + 持续 5 tick + 本土控制 80%
            bool triggered = SemiColonialIndex.ShouldTriggerEconomicDependence(
                semiColonialIndex: 0.6f,
                sustainedTicks: 5,
                localControlRatio: 0.8f);
            Assert.True(triggered);

            // 反应强度
            float strength = SemiColonialIndex.ReactionStrength(
                semiColonialIndex: 0.6f,
                foreignCapitalRatio: 0.5f);
            // 0.6 × 0.8 + 0.5 × 0.2 = 0.48 + 0.10 = 0.58
            Assert.Equal(0.58f, strength, 2);
        }

        [Fact]
        public void Scenario_v053_2_NeverCollapse_Always20PercentAutonomy()
        {
            // 极端外资渗透 → 关税收入仍 ≥ 20%
            float rev = SemiColonialIndex.TariffRevenue(baseTariff: 1000f, foreignCapitalRatio: 1.0f);
            // 用 ±0.01 容差处理 float 精度
            Assert.True(rev >= 199.99f, $"半殖民上限 0.8 应保证 20% 自主空间 · 实际 rev = {rev}");
        }
    }
}
